using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SimEventsProducer.Data;

namespace SimEventsProducer.Api;

/// <summary>
/// The <c>Idempotency-Key</c> request header (IETF httpapi draft). The first
/// request with a key runs and its response is stored in the same transaction
/// as its effects; a retry with the same key and body gets the stored response
/// back. The same key with a different body is 422; a retry while the first
/// request still runs is 409; a missing or malformed key is 400. Keys expire
/// after <see cref="Lifetime"/>.
/// </summary>
public sealed class IdempotencyKey(NetworkDbContext db, TimeProvider clock)
{
    public const string HeaderName = "Idempotency-Key";
    public const string ReplayedHeaderName = "Idempotent-Replayed";
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    /// <summary>
    /// Reads the header. The draft defines it as an RFC 9651 String (quoted);
    /// a bare token is accepted too, since many clients send one.
    /// </summary>
    public static string? Parse(string? header)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        var value = header.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1];
        }

        return value.Length is >= 1 and <= 255 && value.All(c => c is >= '!' and <= '~' && c != '"' && c != '\\')
            ? value
            : null;
    }

    /// <summary>
    /// A fingerprint of the request: SHA-256 of its parsed, canonical JSON form,
    /// so whitespace and property order do not make the same request look different.
    /// </summary>
    public static string Fingerprint<T>(T request) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, JsonSerializerOptions.Web)));

    public async Task<IResult> ExecuteAsync(
        string clientId,
        string key,
        string requestHash,
        Func<CancellationToken, Task<StoredResponse>> handler,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // A retry that arrives while the first request runs waits on the row
        // lock; past this timeout it gets 409 instead of hanging.
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'", cancellationToken);

        int claimed;
        try
        {
            claimed = await db.Database.ExecuteSqlInterpolatedAsync(
                $$"""
                INSERT INTO idempotency_keys (client_id, key, request_hash, status_code, response_body, response_headers, created_at, expires_at)
                VALUES ({{clientId}}, {{key}}, {{requestHash}}, 0, '', '{}'::jsonb, {{now}}, {{now + Lifetime}})
                ON CONFLICT (client_id, key) DO UPDATE
                    SET request_hash = EXCLUDED.request_hash, created_at = EXCLUDED.created_at, expires_at = EXCLUDED.expires_at
                    WHERE idempotency_keys.expires_at < {{now}}
                """,
                cancellationToken);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return Problems.IdempotencyKeyInUse.ToResult();
        }

        if (claimed == 0)
        {
            var existing = await db.IdempotencyRecords.AsNoTracking()
                .SingleAsync(r => r.ClientId == clientId && r.Key == key, cancellationToken);
            if (existing.RequestHash != requestHash)
            {
                return Problems.IdempotencyKeyReused.ToResult();
            }

            return Replay(existing);
        }

        var response = await handler(cancellationToken);
        var record = await db.IdempotencyRecords.SingleAsync(r => r.ClientId == clientId && r.Key == key, cancellationToken);
        record.StatusCode = response.StatusCode;
        record.ResponseBody = response.Body;
        record.ResponseHeaders = response.Headers;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return response.ToResult(replayed: false);
    }

    private static IResult Replay(IdempotencyRecord record) =>
        new StoredResponse(record.StatusCode, record.ResponseBody, record.ResponseHeaders).ToResult(replayed: true);
}

/// <summary>A response that can be stored and sent again byte for byte.</summary>
public sealed record StoredResponse(int StatusCode, string Body, Dictionary<string, string> Headers)
{
    public static StoredResponse Json<T>(int statusCode, T body, Dictionary<string, string>? headers = null) =>
        new(statusCode, JsonSerializer.Serialize(body, JsonSerializerOptions.Web), headers ?? []);

    public static StoredResponse Problem(Microsoft.AspNetCore.Mvc.ProblemDetails problem) =>
        Json(problem.Status ?? StatusCodes.Status500InternalServerError, problem);

    public IResult ToResult(bool replayed) => new Result(this, replayed);

    private sealed class Result(StoredResponse response, bool replayed) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = response.StatusCode;
            foreach (var (name, value) in response.Headers)
            {
                httpContext.Response.Headers[name] = value;
            }

            if (replayed)
            {
                httpContext.Response.Headers[IdempotencyKey.ReplayedHeaderName] = "true";
            }

            httpContext.Response.ContentType = response.StatusCode >= 400 ? "application/problem+json" : "application/json";
            await httpContext.Response.WriteAsync(response.Body);
        }
    }
}

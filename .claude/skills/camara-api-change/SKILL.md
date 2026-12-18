---
name: camara-api-change
description: How to change SimSwapApi's CAMARA endpoints or move to a new CAMARA SimSwap release. Use when touching src/SimSwapApi/Camara or spec/.
---

# Changing the CAMARA API

The CAMARA spec is the contract; the code follows it, never the other way round.

## Moving to a new CAMARA release

1. Copy the release's `code/API_definitions/sim-swap.yaml` and `code/Test_definitions/*.feature`
   from the release tag (not `main`) of github.com/camaraproject/SimSwap into `spec/`, unmodified.
   Update the release name in `spec/README.md`.
2. Run `dotnet test --project tests/SimSwapApi.Tests`. Contract tests validate every response
   against the new spec, so failures show what changed.
3. Read the release's changelog for behaviour that schemas cannot show (new error codes,
   new defaults) and add a test for each, written from the Gherkin scenario.
4. If the major version changed, add the new version beside the old one in
   `SimSwapEndpoints` with Asp.Versioning, and keep both until clients have moved.
5. Update the version in `CamaraOpenApiTransformer`.

## Changing behaviour inside the current release

- Write the failing test first, named after the Gherkin scenario it comes from.
- Errors go through `CamaraError`, so bodies carry both CAMARA `ErrorInfo` and RFC 9457 members.
- Ask the `camara-contract-reviewer` agent to review before opening the PR.

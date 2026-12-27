using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SimSwapApi.Data;

/// <summary>Lets <c>dotnet ef</c> create migrations without a running database or full app config.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<SimSwapDbContext>
{
    public SimSwapDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SimSwapDbContext>().UseSqlServer("Server=localhost;Database=design_time").Options);
}

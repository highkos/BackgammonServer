using System;
using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Backgammon.Server.Data
{
    /// <summary>
    /// Used only by <c>dotnet ef</c>. Keeping a design-time factory means migration commands
    /// never have to boot the real host, so they work without production secrets and without
    /// touching the live database.
    /// </summary>
    public sealed class BackgammonDbContextFactory : IDesignTimeDbContextFactory<BackgammonDbContext>
    {
        public BackgammonDbContext CreateDbContext(string[] args)
        {
            var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Default");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                var path = Path.Combine(Path.GetTempPath(), "backgammon-design.db");
                connectionString = "Data Source=" + path;
            }

            var options = new DbContextOptionsBuilder<BackgammonDbContext>()
                .UseSqlite(connectionString)
                .Options;

            return new BackgammonDbContext(options);
        }
    }
}

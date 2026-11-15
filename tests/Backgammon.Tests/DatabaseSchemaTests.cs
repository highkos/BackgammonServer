using System;
using System.IO;
using System.Linq;
using Backgammon.Server.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backgammon.Tests
{
    /// <summary>
    /// Guards the EF Core migration against drift. A model change without a matching
    /// migration would otherwise only surface as a runtime failure on the live server.
    /// </summary>
    public sealed class DatabaseSchemaTests
    {
        [Fact]
        public void Model_HasNoPendingChanges()
        {
            using var database = TempDatabase.Create();
            using var db = database.CreateContext();

            Assert.False(
                db.Database.HasPendingModelChanges(),
                "The EF Core model has changes that are not captured by a migration. " +
                "Run 'dotnet ef migrations add <Name> --project src\\Backgammon.Server'.");
        }

        [Fact]
        public void Migrations_AreFullyApplied()
        {
            using var database = TempDatabase.Create();
            using var db = database.CreateContext();

            Assert.Empty(db.Database.GetPendingMigrations());
        }

        [Fact]
        public void Schema_ContainsEveryStage1AndStage2Table()
        {
            using var database = TempDatabase.Create();
            using var db = database.CreateContext();

            var expected = new[]
            {
                "Players",
                "Matches",
                "MatchDiceRolls",
                "MatchMoves",
                "RatingHistory",
                "ChatMessages",
                "MessageDeliveries",
                "ChatRooms",
                "Friendships",
                "Blocks",
                "Reports",
                "Seasons",
                "PlayerSeasonStats",
                "LeaderboardSnapshots",
            };

            var actual = db.Database
                .SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'table'")
                .ToList();

            foreach (var table in expected)
            {
                Assert.Contains(table, actual);
            }
        }

        [Fact]
        public void Players_HasEveryStage2Column()
        {
            using var database = TempDatabase.Create();
            using var db = database.CreateContext();

            var columns = db.Database
                .SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Players')")
                .ToList();

            var expected = new[]
            {
                "MuteUntilUtc",
                "ChatViolationCount",
                "ChatViolationWindowStartUtc",
                "TermsAcceptedVersion",
                "TermsAcceptedAtUtc",
                "HidePresence",
                "IsBanned",
            };

            foreach (var column in expected)
            {
                Assert.Contains(column, columns);
            }
        }

        [Fact]
        public void Seasons_AllowsOnlyOneActiveRow()
        {
            using var database = TempDatabase.Create();
            using var db = database.CreateContext();

            db.Seasons.Add(new SeasonEntity
            {
                Id = "s1",
                Name = "Season 1",
                StartsAtUtc = DateTimeOffset.UnixEpoch,
                EndsAtUtc = DateTimeOffset.UnixEpoch.AddDays(90),
                IsActive = true,
            });
            db.SaveChanges();

            db.Seasons.Add(new SeasonEntity
            {
                Id = "s2",
                Name = "Season 2",
                StartsAtUtc = DateTimeOffset.UnixEpoch,
                EndsAtUtc = DateTimeOffset.UnixEpoch.AddDays(180),
                IsActive = true,
            });

            Assert.ThrowsAny<DbUpdateException>(() => db.SaveChanges());
        }

        private sealed class TempDatabase : IDisposable
        {
            private readonly string _directory;
            private readonly DbContextOptions<BackgammonDbContext> _options;

            private TempDatabase(string directory, DbContextOptions<BackgammonDbContext> options)
            {
                _directory = directory;
                _options = options;
            }

            public static TempDatabase Create()
            {
                var directory = Path.Combine(Path.GetTempPath(), "bg-schema-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "schema.db");

                var options = new DbContextOptionsBuilder<BackgammonDbContext>()
                    .UseSqlite("Data Source=" + path)
                    .Options;

                var database = new TempDatabase(directory, options);
                using var db = database.CreateContext();
                db.Database.Migrate();
                return database;
            }

            public BackgammonDbContext CreateContext() => new BackgammonDbContext(_options);

            public void Dispose()
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

                for (var attempt = 0; attempt < 10; attempt++)
                {
                    try
                    {
                        if (!Directory.Exists(_directory))
                        {
                            return;
                        }

                        Directory.Delete(_directory, recursive: true);
                        return;
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
        }
    }
}

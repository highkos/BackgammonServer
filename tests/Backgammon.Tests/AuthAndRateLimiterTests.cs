using System;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using Backgammon.Server.Auth;
using Backgammon.Server.Chat;
using Backgammon.Server.Configuration;
using Backgammon.Server.Infrastructure;
using Backgammon.Contracts.Protocol;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Backgammon.Tests
{
    public sealed class AuthTests
    {
        private static AuthOptions Options()
        {
            return new AuthOptions
            {
                SigningKey = new string('k', 48),
                DeviceIdPepper = new string('p', 48),
                Issuer = "backgammon",
                Audience = "backgammon-client",
                AccessTokenMinutes = 15,
                DisplayNameMinLength = 3,
                DisplayNameMaxLength = 20,
            };
        }

        [Theory]
        [InlineData("Ali")]
        [InlineData("ali_92")]
        [InlineData("Back Gammon")]
        [InlineData("Çağrı")]
        [InlineData("a-b-c")]
        public void DisplayName_AcceptsValidNames(string input)
        {
            var validator = new DisplayNameValidator(Microsoft.Extensions.Options.Options.Create(Options()));

            Assert.True(validator.TryNormalize(input, out var normalized, out var error), error);
            Assert.Equal(input.Trim(), normalized);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("ab")]
        [InlineData("this-name-is-way-too-long-for-the-limit")]
        [InlineData("has  two spaces")]
        [InlineData("bad!char")]
        [InlineData("12345")]
        [InlineData("<script>")]
        public void DisplayName_RejectsInvalidNames(string? input)
        {
            var validator = new DisplayNameValidator(Microsoft.Extensions.Options.Options.Create(Options()));

            Assert.False(validator.TryNormalize(input, out _, out var error));
            Assert.False(string.IsNullOrWhiteSpace(error));
        }

        [Fact]
        public void DisplayName_IndexNormalisationIsCaseInsensitive()
        {
            Assert.Equal("ALI", DisplayNameValidator.NormalizeForIndex("  ali "));
        }

        [Fact]
        public void DeviceIdHasher_IsStableAndOpaque()
        {
            var hasher = new DeviceIdHasher(Microsoft.Extensions.Options.Options.Create(Options()));

            Assert.True(hasher.TryHash("device-identifier-1", out var first, out _));
            Assert.True(hasher.TryHash("device-identifier-1", out var second, out _));
            Assert.True(hasher.TryHash("device-identifier-2", out var other, out _));

            Assert.Equal(first, second);
            Assert.NotEqual(first, other);
            Assert.DoesNotContain("device-identifier", first, StringComparison.Ordinal);
            Assert.Equal(64, first.Length);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("short")]
        public void DeviceIdHasher_RejectsBadInput(string? deviceId)
        {
            var hasher = new DeviceIdHasher(Microsoft.Extensions.Options.Options.Create(Options()));

            Assert.False(hasher.TryHash(deviceId, out _, out var error));
            Assert.False(string.IsNullOrWhiteSpace(error));
        }

        [Fact]
        public void TokenService_IssuesATokenThatValidates()
        {
            var service = new TokenService(Microsoft.Extensions.Options.Options.Create(Options()));

            var (token, expiresAt) = service.Issue("p1", "Ali", isBot: false);

            var handler = new JwtSecurityTokenHandler();
            var principal = handler.ValidateToken(token, service.CreateValidationParameters(), out _);

            Assert.Equal("p1", principal.FindFirst(PlayerClaims.PlayerId)!.Value);
            Assert.Equal("Ali", principal.FindFirst(PlayerClaims.DisplayName)!.Value);
            Assert.Equal("0", principal.FindFirst(PlayerClaims.IsBot)!.Value);
            Assert.True(expiresAt > DateTimeOffset.UtcNow);
        }

        [Fact]
        public void TokenService_RejectsATokenSignedWithAnotherKey()
        {
            var service = new TokenService(Microsoft.Extensions.Options.Options.Create(Options()));

            var other = Options();
            other.SigningKey = new string('z', 48);
            var foreign = new TokenService(Microsoft.Extensions.Options.Options.Create(other));

            var (token, _) = foreign.Issue("p1", "Ali", isBot: false);

            Assert.ThrowsAny<SecurityTokenException>(
                () => new JwtSecurityTokenHandler().ValidateToken(token, service.CreateValidationParameters(), out _));
        }

        [Fact]
        public void TokenService_MarksBotTokens()
        {
            var service = new TokenService(Microsoft.Extensions.Options.Options.Create(Options()));

            var (token, _) = service.Issue("bot1", "Bot", isBot: true);
            var principal = new JwtSecurityTokenHandler().ValidateToken(token, service.CreateValidationParameters(), out _);

            Assert.Equal("1", principal.FindFirst(PlayerClaims.IsBot)!.Value);
        }
    }

    public sealed class RateLimiterTests
    {
        [Fact]
        public void TokenBucket_AllowsTheBurstThenRefuses()
        {
            var limiter = new TokenBucketRateLimiter(callsPerSecond: 1, burst: 3);

            Assert.True(limiter.TryAcquire("c1"));
            Assert.True(limiter.TryAcquire("c1"));
            Assert.True(limiter.TryAcquire("c1"));
            Assert.False(limiter.TryAcquire("c1"));
        }

        [Fact]
        public void TokenBucket_IsPerKey()
        {
            var limiter = new TokenBucketRateLimiter(callsPerSecond: 1, burst: 1);

            Assert.True(limiter.TryAcquire("c1"));
            Assert.False(limiter.TryAcquire("c1"));
            Assert.True(limiter.TryAcquire("c2"));
        }

        [Fact]
        public void TokenBucket_ForgetResetsTheBucket()
        {
            var limiter = new TokenBucketRateLimiter(callsPerSecond: 1, burst: 1);

            Assert.True(limiter.TryAcquire("c1"));
            Assert.False(limiter.TryAcquire("c1"));

            limiter.Forget("c1");

            Assert.True(limiter.TryAcquire("c1"));
        }

        [Fact]
        public void TokenBucket_RejectsANonPositiveRate()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new TokenBucketRateLimiter(0, 1));
        }

        [Fact]
        public void QuickChat_EnforcesTheMinimumInterval()
        {
            var limiter = new QuickChatRateLimiter(Microsoft.Extensions.Options.Options.Create(new ChatOptions
            {
                MinIntervalMs = 60000,
                MaxPerMatch = 10,
            }));

            limiter.Enforce("p1", "m1");

            var error = Assert.Throws<GameException>(() => limiter.Enforce("p1", "m1"));
            Assert.Equal(ErrorCode.RateLimited, error.Code);
        }

        [Fact]
        public void QuickChat_EnforcesThePerMatchCap()
        {
            var limiter = new QuickChatRateLimiter(Microsoft.Extensions.Options.Options.Create(new ChatOptions
            {
                MinIntervalMs = 0,
                MaxPerMatch = 2,
            }));

            limiter.Enforce("p1", "m1");
            limiter.Enforce("p1", "m1");

            var error = Assert.Throws<GameException>(() => limiter.Enforce("p1", "m1"));
            Assert.Equal(ErrorCode.RateLimited, error.Code);
        }

        [Fact]
        public void QuickChat_ForgetMatchClearsOnlyThatMatch()
        {
            var limiter = new QuickChatRateLimiter(Microsoft.Extensions.Options.Options.Create(new ChatOptions
            {
                MinIntervalMs = 0,
                MaxPerMatch = 1,
            }));

            limiter.Enforce("p1", "m1");
            limiter.Enforce("p1", "m2");

            limiter.ForgetMatch("m1");

            limiter.Enforce("p1", "m1");
            Assert.Throws<GameException>(() => limiter.Enforce("p1", "m2"));
        }

        [Fact]
        public void SequenceGenerator_IsMonotonic()
        {
            var generator = new SequenceGenerator();

            var values = Enumerable.Range(0, 100).Select(_ => generator.Next()).ToArray();

            Assert.Equal(values.OrderBy(v => v).ToArray(), values);
            Assert.Equal(values.Length, values.Distinct().Count());
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Backgammon.Server.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Backgammon.Server.Auth
{
    public static class PlayerClaims
    {
        public const string PlayerId = "pid";
        public const string DisplayName = "pname";
        public const string IsBot = "bot";
    }

    /// <summary>
    /// Validates and normalises display names. Rules are intentionally strict: the
    /// name is shown to other players and is the only free-form text in Stage 1.
    /// </summary>
    public sealed class DisplayNameValidator
    {
        private readonly AuthOptions _options;

        public DisplayNameValidator(IOptions<AuthOptions> options)
        {
            _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        }

        public bool TryNormalize(string? input, out string normalized, out string error)
        {
            normalized = string.Empty;
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(input))
            {
                error = "display name is required";
                return false;
            }

            var trimmed = input!.Trim();
            if (trimmed.Length < _options.DisplayNameMinLength || trimmed.Length > _options.DisplayNameMaxLength)
            {
                error = string.Format(
                    CultureInfo.InvariantCulture,
                    "display name must be {0}-{1} characters",
                    _options.DisplayNameMinLength,
                    _options.DisplayNameMaxLength);
                return false;
            }

            var hasLetter = false;
            var previousWasSpace = false;
            foreach (var ch in trimmed)
            {
                if (ch == ' ')
                {
                    if (previousWasSpace)
                    {
                        error = "display name must not contain consecutive spaces";
                        return false;
                    }

                    previousWasSpace = true;
                    continue;
                }

                previousWasSpace = false;

                if (char.IsLetter(ch))
                {
                    hasLetter = true;
                    continue;
                }

                if (char.IsDigit(ch) || ch == '_' || ch == '-')
                {
                    continue;
                }

                error = "display name may only contain letters, digits, space, '_' and '-'";
                return false;
            }

            if (!hasLetter)
            {
                error = "display name must contain at least one letter";
                return false;
            }

            normalized = trimmed;
            return true;
        }

        public static string NormalizeForIndex(string displayName)
        {
            return displayName.Trim().ToUpperInvariant();
        }
    }

    /// <summary>
    /// Derives a stable, opaque account identifier from a device identifier using
    /// HMAC-SHA256 with a server-side pepper. The raw device identifier never leaves
    /// the client and is never persisted.
    /// </summary>
    public sealed class DeviceIdHasher
    {
        private readonly byte[] _pepper;

        public DeviceIdHasher(IOptions<AuthOptions> options)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            _pepper = Encoding.UTF8.GetBytes(options.Value.DeviceIdPepper);
        }

        public bool TryHash(string? deviceId, out string hash, out string error)
        {
            hash = string.Empty;
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(deviceId))
            {
                error = "device id is required";
                return false;
            }

            var trimmed = deviceId!.Trim();
            if (trimmed.Length < 8 || trimmed.Length > 256)
            {
                error = "device id must be 8-256 characters";
                return false;
            }

            using var hmac = new HMACSHA256(_pepper);
            var digest = hmac.ComputeHash(Encoding.UTF8.GetBytes(trimmed));
            hash = Convert.ToHexString(digest).ToLowerInvariant();
            return true;
        }
    }

    /// <summary>Issues and validates short-lived HS256 access tokens.</summary>
    public sealed class TokenService
    {
        private readonly AuthOptions _options;
        private readonly SymmetricSecurityKey _key;
        private readonly JwtSecurityTokenHandler _handler = new JwtSecurityTokenHandler();

        public TokenService(IOptions<AuthOptions> options)
        {
            _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
            _key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey));
        }

        public (string Token, DateTimeOffset ExpiresAt) Issue(string playerId, string displayName, bool isBot)
        {
            var now = DateTimeOffset.UtcNow;
            var expires = now.AddMinutes(_options.AccessTokenMinutes);

            var claims = new List<Claim>
            {
                new Claim(PlayerClaims.PlayerId, playerId),
                new Claim(PlayerClaims.DisplayName, displayName),
                new Claim(PlayerClaims.IsBot, isBot ? "1" : "0"),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            };

            var token = new JwtSecurityToken(
                issuer: _options.Issuer,
                audience: _options.Audience,
                claims: claims,
                notBefore: now.UtcDateTime,
                expires: expires.UtcDateTime,
                signingCredentials: new SigningCredentials(_key, SecurityAlgorithms.HmacSha256));

            return (_handler.WriteToken(token), expires);
        }

        public TokenValidationParameters CreateValidationParameters()
        {
            return new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = _options.Issuer,
                ValidateAudience = true,
                ValidAudience = _options.Audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = _key,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
                NameClaimType = PlayerClaims.PlayerId,
            };
        }
    }
}

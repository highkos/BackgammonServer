using MessagePack;

namespace Backgammon.Contracts.Dto
{
    /// <summary>
    /// Guest login. The device identifier is generated once by the client and kept
    /// in platform-secure storage; the server derives the account from it and never
    /// stores the raw value.
    /// </summary>
    [MessagePackObject]
    public sealed class GuestLoginRequest
    {
        [Key(0)]
        public string DeviceId { get; set; } = string.Empty;

        /// <summary>Optional preferred display name. Ignored if invalid or taken.</summary>
        [Key(1)]
        public string? PreferredDisplayName { get; set; }

        [Key(2)]
        public int ProtocolVersion { get; set; }
    }

    [MessagePackObject]
    public sealed class LoginResponse
    {
        [Key(0)]
        public string AccessToken { get; set; } = string.Empty;

        /// <summary>UTC expiry of <see cref="AccessToken"/>.</summary>
        [Key(1)]
        public long ExpiresAtUnixMs { get; set; }

        [Key(2)]
        public PlayerDto Player { get; set; } = new PlayerDto();

        /// <summary>True when this call created a brand-new account.</summary>
        [Key(3)]
        public bool IsNewAccount { get; set; }

        [Key(4)]
        public int ProtocolVersion { get; set; }
    }

    [MessagePackObject]
    public sealed class SetDisplayNameRequest
    {
        [Key(0)]
        public string DisplayName { get; set; } = string.Empty;
    }

    [MessagePackObject]
    public sealed class SetDisplayNameResponse
    {
        [Key(0)]
        public PlayerDto Player { get; set; } = new PlayerDto();
    }

    /// <summary>
    /// Google Play requirement: the player must be able to delete their account and
    /// all associated data from inside the app.
    /// </summary>
    [MessagePackObject]
    public sealed class DeleteAccountRequest
    {
        /// <summary>Must equal the caller's own display name; guards against accidents.</summary>
        [Key(0)]
        public string ConfirmationDisplayName { get; set; } = string.Empty;
    }

    [MessagePackObject]
    public sealed class DeleteAccountResponse
    {
        [Key(0)]
        public bool Deleted { get; set; }
    }
}

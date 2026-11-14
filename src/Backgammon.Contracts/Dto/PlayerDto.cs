using MessagePack;

namespace Backgammon.Contracts.Dto
{
    /// <summary>
    /// Public view of a player. Contains no personal data beyond the chosen display
    /// name and the opaque account id.
    /// </summary>
    [MessagePackObject]
    public sealed class PlayerDto
    {
        [Key(0)]
        public string PlayerId { get; set; } = string.Empty;

        [Key(1)]
        public string DisplayName { get; set; } = string.Empty;

        /// <summary>True when this seat is filled by a server-side bot.</summary>
        [Key(2)]
        public bool IsBot { get; set; }

        /// <summary>Rating used for matchmaking. Bots report 0.</summary>
        [Key(3)]
        public int Rating { get; set; }
    }
}

using MessagePack;

namespace Backgammon.Contracts.Dto
{
    /// <summary>Which side of the board a checker belongs to.</summary>
    public enum CheckerColor : byte
    {
        None = 0,
        White = 1,
        Black = 2,
    }

    /// <summary>
    /// One of the 24 board points. <see cref="Count"/> is always non-negative and
    /// <see cref="Owner"/> is <see cref="CheckerColor.None"/> when the point is empty.
    /// </summary>
    [MessagePackObject]
    public sealed class PointDto
    {
        [Key(0)]
        public CheckerColor Owner { get; set; }

        [Key(1)]
        public sbyte Count { get; set; }
    }

    /// <summary>
    /// Complete, self-contained board state. Point indices are 0..23 in the
    /// canonical backgammon numbering used by <c>Backgammon.Rules</c>.
    /// </summary>
    [MessagePackObject]
    public sealed class BoardStateDto
    {
        public const int PointCount = 24;

        /// <summary>Sentinel <see cref="MoveDto.From"/> value meaning "from the bar".</summary>
        public const sbyte FromBar = -1;

        /// <summary>Sentinel <see cref="MoveDto.To"/> value meaning "bear off".</summary>
        public const sbyte ToBorneOff = 24;

        [Key(0)]
        public PointDto[] Points { get; set; } = CreateEmptyPoints();

        [Key(1)]
        public sbyte WhiteOnBar { get; set; }

        [Key(2)]
        public sbyte BlackOnBar { get; set; }

        [Key(3)]
        public sbyte WhiteBorneOff { get; set; }

        [Key(4)]
        public sbyte BlackBorneOff { get; set; }

        public static PointDto[] CreateEmptyPoints()
        {
            var points = new PointDto[PointCount];
            for (var i = 0; i < points.Length; i++)
            {
                points[i] = new PointDto();
            }

            return points;
        }

        public BoardStateDto Clone()
        {
            var points = new PointDto[Points.Length];
            for (var i = 0; i < Points.Length; i++)
            {
                points[i] = new PointDto { Owner = Points[i].Owner, Count = Points[i].Count };
            }

            return new BoardStateDto
            {
                Points = points,
                WhiteOnBar = WhiteOnBar,
                BlackOnBar = BlackOnBar,
                WhiteBorneOff = WhiteBorneOff,
                BlackBorneOff = BlackBorneOff,
            };
        }
    }

    /// <summary>
    /// A single checker movement. A turn is submitted as an ordered array of these.
    /// </summary>
    [MessagePackObject]
    public sealed class MoveDto
    {
        /// <summary>0..23, or <see cref="BoardStateDto.FromBar"/>.</summary>
        [Key(0)]
        public sbyte From { get; set; }

        /// <summary>0..23, or <see cref="BoardStateDto.ToBorneOff"/>.</summary>
        [Key(1)]
        public sbyte To { get; set; }

        /// <summary>The die (1..6) consumed by this move.</summary>
        [Key(2)]
        public byte Die { get; set; }

        public override string ToString()
        {
            return string.Concat(From.ToString(), "->", To.ToString(), " (", Die.ToString(), ")");
        }
    }

    /// <summary>Dice rolled by the server for one turn.</summary>
    [MessagePackObject]
    public sealed class DiceRollDto
    {
        [Key(0)]
        public byte Die1 { get; set; }

        [Key(1)]
        public byte Die2 { get; set; }

        /// <summary>True when both dice are equal (four moves available).</summary>
        [Key(2)]
        public bool IsDouble { get; set; }

        /// <summary>Dice still unused in the current turn, in play order.</summary>
        [Key(3)]
        public byte[] Remaining { get; set; } = System.Array.Empty<byte>();
    }
}

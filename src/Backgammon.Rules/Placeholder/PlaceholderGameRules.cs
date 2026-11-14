using System;
using System.Collections.Generic;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;

namespace Backgammon.Rules.Placeholder
{
    /// <summary>
    /// <b>PLACEHOLDER — NOT REAL BACKGAMMON RULES.</b>
    /// </summary>
    /// <remarks>
    /// This implementation exists only so that the server, the client and the tests
    /// have a working <see cref="IGameRules"/> to talk to while the real engine is
    /// being written. It is deliberately simplified:
    /// <list type="bullet">
    /// <item>a checker may only move the exact distance of the die, in the correct
    /// direction — that part is real;</item>
    /// <item>a point occupied by the opponent is treated as <b>blocked</b>; hitting a
    /// blot is <b>not</b> implemented;</item>
    /// <item>the "must play the higher die" and "must use both dice if possible"
    /// obligations are <b>not</b> enforced;</item>
    /// <item>bearing off only requires all own checkers to be in the home board and
    /// the die to be at least the distance — the "highest checker" rule is
    /// <b>not</b> enforced;</item>
    /// <item>scoring is a simplified single/gammon/backgammon calculation.</item>
    /// </list>
    /// The real engine will replace this class behind the same
    /// <see cref="IGameRules"/> interface. Nothing outside this folder may depend on
    /// the placeholder type.
    /// </remarks>
    public sealed class PlaceholderGameRules : IGameRules
    {
        public const int CheckersPerPlayer = 15;
        public const int HomeBoardSize = 6;

        public string Name => "placeholder-v1";

        public BoardStateDto CreateInitialBoard()
        {
            var board = new BoardStateDto();

            // Canonical opening position. White's home board is 0..5 and white moves
            // towards 0; black's home board is 18..23 and black moves towards 23.
            Set(board, 0, CheckerColor.White, 2);
            Set(board, 11, CheckerColor.White, 5);
            Set(board, 16, CheckerColor.White, 3);
            Set(board, 18, CheckerColor.White, 5);

            Set(board, 23, CheckerColor.Black, 2);
            Set(board, 12, CheckerColor.Black, 5);
            Set(board, 7, CheckerColor.Black, 3);
            Set(board, 5, CheckerColor.Black, 5);

            return board;
        }

        public IReadOnlyList<MoveDto> GetLegalMoves(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> remainingDice)
        {
            if (board == null)
            {
                throw new ArgumentNullException(nameof(board));
            }

            if (remainingDice == null)
            {
                throw new ArgumentNullException(nameof(remainingDice));
            }

            var moves = new List<MoveDto>();
            if (player == CheckerColor.None)
            {
                return moves;
            }

            var seenDice = new HashSet<byte>();
            foreach (var die in remainingDice)
            {
                if (die < 1 || die > 6 || !seenDice.Add(die))
                {
                    continue;
                }

                var onBar = player == CheckerColor.White ? board.WhiteOnBar : board.BlackOnBar;
                if (onBar > 0)
                {
                    var entry = EntryPoint(player, die);
                    if (CanLand(board, entry, player))
                    {
                        moves.Add(new MoveDto { From = BoardStateDto.FromBar, To = entry, Die = die });
                    }

                    continue;
                }

                for (sbyte from = 0; from < BoardStateDto.PointCount; from++)
                {
                    if (board.Points[from].Owner != player || board.Points[from].Count <= 0)
                    {
                        continue;
                    }

                    var to = (sbyte)(player == CheckerColor.White ? from - die : from + die);
                    if (to >= 0 && to < BoardStateDto.PointCount)
                    {
                        if (CanLand(board, to, player))
                        {
                            moves.Add(new MoveDto { From = from, To = to, Die = die });
                        }
                    }
                    else if (CanBearOff(board, player, from, die))
                    {
                        moves.Add(new MoveDto { From = from, To = BoardStateDto.ToBorneOff, Die = die });
                    }
                }
            }

            return moves;
        }

        public TurnApplicationResult ApplyTurn(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> dice,
            IReadOnlyList<MoveDto> moves)
        {
            if (board == null)
            {
                throw new ArgumentNullException(nameof(board));
            }

            if (dice == null)
            {
                throw new ArgumentNullException(nameof(dice));
            }

            if (moves == null)
            {
                throw new ArgumentNullException(nameof(moves));
            }

            if (player == CheckerColor.None)
            {
                return TurnApplicationResult.Failure(ErrorCode.InvalidRequest, "player is None", board);
            }

            var working = board.Clone();
            var remaining = new List<byte>(dice);

            foreach (var move in moves)
            {
                if (move == null)
                {
                    return TurnApplicationResult.Failure(ErrorCode.InvalidRequest, "null move", board);
                }

                var dieIndex = remaining.IndexOf(move.Die);
                if (dieIndex < 0)
                {
                    return TurnApplicationResult.Failure(
                        ErrorCode.DiceMismatch,
                        "die " + move.Die + " is not available",
                        board);
                }

                if (!TryApplySingle(working, player, move, out var error))
                {
                    return TurnApplicationResult.Failure(ErrorCode.IllegalMove, error, board);
                }

                remaining.RemoveAt(dieIndex);
            }

            return TurnApplicationResult.Success(working, remaining);
        }

        public MatchOutcome? EvaluateOutcome(BoardStateDto board)
        {
            if (board == null)
            {
                throw new ArgumentNullException(nameof(board));
            }

            if (board.WhiteBorneOff >= CheckersPerPlayer)
            {
                return new MatchOutcome(CheckerColor.White, ScoreFor(board, CheckerColor.White));
            }

            if (board.BlackBorneOff >= CheckersPerPlayer)
            {
                return new MatchOutcome(CheckerColor.Black, ScoreFor(board, CheckerColor.Black));
            }

            return null;
        }

        /// <summary>Expands a raw dice pair into the list of dice actually playable.</summary>
        public static IReadOnlyList<byte> ExpandDice(byte die1, byte die2)
        {
            if (die1 == die2)
            {
                return new[] { die1, die1, die1, die1 };
            }

            return new[] { die1, die2 };
        }

        private static int ScoreFor(BoardStateDto board, CheckerColor winner)
        {
            var loser = winner == CheckerColor.White ? CheckerColor.Black : CheckerColor.White;
            var loserBorneOff = loser == CheckerColor.White ? board.WhiteBorneOff : board.BlackBorneOff;
            if (loserBorneOff > 0)
            {
                return 1;
            }

            var loserOnBar = loser == CheckerColor.White ? board.WhiteOnBar : board.BlackOnBar;
            if (loserOnBar > 0)
            {
                return 3;
            }

            // Backgammon: the loser still has a checker in the winner's home board.
            var homeStart = winner == CheckerColor.White ? 0 : BoardStateDto.PointCount - HomeBoardSize;
            for (var i = homeStart; i < homeStart + HomeBoardSize; i++)
            {
                if (board.Points[i].Owner == loser && board.Points[i].Count > 0)
                {
                    return 3;
                }
            }

            return 2;
        }

        private static bool TryApplySingle(
            BoardStateDto board,
            CheckerColor player,
            MoveDto move,
            out string error)
        {
            error = string.Empty;

            if (move.Die < 1 || move.Die > 6)
            {
                error = "die out of range";
                return false;
            }

            if (move.From == BoardStateDto.FromBar)
            {
                var onBar = player == CheckerColor.White ? board.WhiteOnBar : board.BlackOnBar;
                if (onBar <= 0)
                {
                    error = "no checker on the bar";
                    return false;
                }

                var entry = EntryPoint(player, move.Die);
                if (move.To != entry)
                {
                    error = "bar entry must be point " + entry;
                    return false;
                }

                if (!CanLand(board, entry, player))
                {
                    error = "entry point is blocked";
                    return false;
                }

                if (player == CheckerColor.White)
                {
                    board.WhiteOnBar--;
                }
                else
                {
                    board.BlackOnBar--;
                }

                Add(board, entry, player, 1);
                return true;
            }

            if (move.From < 0 || move.From >= BoardStateDto.PointCount)
            {
                error = "from out of range";
                return false;
            }

            var fromPoint = board.Points[move.From];
            if (fromPoint.Owner != player || fromPoint.Count <= 0)
            {
                error = "no own checker on point " + move.From;
                return false;
            }

            if (move.To == BoardStateDto.ToBorneOff)
            {
                if (!CanBearOff(board, player, move.From, move.Die))
                {
                    error = "cannot bear off from point " + move.From + " with die " + move.Die;
                    return false;
                }

                Remove(board, move.From, player, 1);
                if (player == CheckerColor.White)
                {
                    board.WhiteBorneOff++;
                }
                else
                {
                    board.BlackBorneOff++;
                }

                return true;
            }

            if (move.To < 0 || move.To >= BoardStateDto.PointCount)
            {
                error = "to out of range";
                return false;
            }

            var expected = player == CheckerColor.White ? move.From - move.Die : move.From + move.Die;
            if (move.To != expected)
            {
                error = "point " + move.From + " with die " + move.Die + " must land on " + expected;
                return false;
            }

            if (!CanLand(board, move.To, player))
            {
                error = "point " + move.To + " is blocked";
                return false;
            }

            Remove(board, move.From, player, 1);
            Add(board, move.To, player, 1);
            return true;
        }

        private static sbyte EntryPoint(CheckerColor player, byte die)
        {
            return player == CheckerColor.White
                ? (sbyte)(BoardStateDto.PointCount - die)
                : (sbyte)(die - 1);
        }

        private static bool CanLand(BoardStateDto board, sbyte point, CheckerColor player)
        {
            var target = board.Points[point];
            return target.Owner == CheckerColor.None || target.Owner == player;
        }

        private static bool CanBearOff(BoardStateDto board, CheckerColor player, sbyte from, byte die)
        {
            var onBar = player == CheckerColor.White ? board.WhiteOnBar : board.BlackOnBar;
            if (onBar > 0)
            {
                return false;
            }

            var homeStart = player == CheckerColor.White ? 0 : BoardStateDto.PointCount - HomeBoardSize;
            for (var i = 0; i < BoardStateDto.PointCount; i++)
            {
                if (i >= homeStart && i < homeStart + HomeBoardSize)
                {
                    continue;
                }

                if (board.Points[i].Owner == player && board.Points[i].Count > 0)
                {
                    return false;
                }
            }

            var distance = player == CheckerColor.White
                ? from + 1
                : BoardStateDto.PointCount - from;

            return die >= distance;
        }

        private static void Set(BoardStateDto board, int point, CheckerColor owner, sbyte count)
        {
            board.Points[point].Owner = owner;
            board.Points[point].Count = count;
        }

        private static void Add(BoardStateDto board, int point, CheckerColor owner, sbyte count)
        {
            var p = board.Points[point];
            if (p.Owner == CheckerColor.None)
            {
                p.Owner = owner;
                p.Count = count;
                return;
            }

            p.Count += count;
        }

        private static void Remove(BoardStateDto board, int point, CheckerColor owner, sbyte count)
        {
            var p = board.Points[point];
            p.Count -= count;
            if (p.Count <= 0)
            {
                p.Count = 0;
                p.Owner = CheckerColor.None;
            }
        }
    }
}

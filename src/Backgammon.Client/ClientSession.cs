using System;
using System.Threading;
using Backgammon.Contracts.Dto;
using Grpc.Core;
using Grpc.Net.Client;

namespace Backgammon.Client
{
    /// <summary>
    /// An authenticated connection that several hub clients can share: one gRPC channel and
    /// one access token, so a player holds a single HTTP/2 connection instead of one per hub.
    /// </summary>
    /// <remarks>
    /// A session is immutable and short-lived: it is replaced on every reconnect. Holding a
    /// stale instance is harmless (the channel is disposed), but callers should always take
    /// the current one from <see cref="BackgammonClient.Session"/> or the
    /// <see cref="BackgammonClient.SessionEstablished"/> event.
    /// </remarks>
    public sealed class ClientSession
    {
        public ClientSession(GrpcChannel channel, string accessToken, PlayerDto player)
        {
            Channel = channel ?? throw new ArgumentNullException(nameof(channel));
            AccessToken = accessToken ?? throw new ArgumentNullException(nameof(accessToken));
            Player = player ?? throw new ArgumentNullException(nameof(player));
        }

        /// <summary>The shared gRPC channel. Owned by <see cref="BackgammonClient"/>; do not dispose.</summary>
        public GrpcChannel Channel { get; }

        /// <summary>Bearer token for the <c>authorization</c> metadata entry.</summary>
        public string AccessToken { get; }

        /// <summary>The authenticated player.</summary>
        public PlayerDto Player { get; }

        /// <summary>Builds call options carrying the bearer token.</summary>
        public CallOptions CreateCallOptions(CancellationToken cancellationToken = default)
        {
            return new CallOptions(
                new Metadata { { "authorization", "Bearer " + AccessToken } },
                deadline: null,
                cancellationToken: cancellationToken);
        }
    }
}

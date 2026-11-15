using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Chat
{
    /// <summary>
    /// Serialises chat writes per channel and coalesces them into one transaction.
    /// </summary>
    /// <remarks>
    /// <para>
    /// SQLite allows a single writer, so N concurrent chat inserts would otherwise queue on
    /// the database lock and each pay a full fsync. Instead every channel owns one actor
    /// loop: it takes the first pending write, waits up to <c>Chat:BatchWindowMs</c> for
    /// companions, assigns the sequence numbers in memory and commits the whole batch once
    /// (ADR-030).
    /// </para>
    /// <para>
    /// Sequence numbers are allocated by the actor, never by the database, so they are
    /// gap-free per channel and a client can detect a missed message by comparing them.
    /// </para>
    /// </remarks>
    public sealed class ChatWritePipeline : IAsyncDisposable
    {
        private const int MaxBatchSize = 64;

        private readonly IDbContextFactory<BackgammonDbContext> _factory;
        private readonly ChatOptions _options;
        private readonly ILogger<ChatWritePipeline> _log;
        private readonly ConcurrentDictionary<string, ChannelState> _channels =
            new ConcurrentDictionary<string, ChannelState>(StringComparer.Ordinal);

        private volatile bool _disposed;

        public ChatWritePipeline(
            IDbContextFactory<BackgammonDbContext> factory,
            IOptions<ChatOptions> options,
            ILogger<ChatWritePipeline> log)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        /// <summary>
        /// Persists one message and returns the stored row, with <c>Sequence</c> filled in.
        /// </summary>
        public Task<ChatMessageEntity> AppendAsync(ChatMessageEntity message, CancellationToken cancellationToken)
        {
            if (message is null)
            {
                throw new ArgumentNullException(nameof(message));
            }

            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(ChatWritePipeline));
            }

            var state = _channels.GetOrAdd(message.ChannelId, _ => new ChannelState());
            state.EnsureStarted(this);

            var pending = new PendingWrite(message, cancellationToken);
            if (!state.Writer.TryWrite(pending))
            {
                throw new InvalidOperationException("The chat write pipeline is shutting down.");
            }

            return pending.Completion.Task;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            foreach (var state in _channels.Values)
            {
                state.Writer.TryComplete();
            }

            foreach (var state in _channels.Values)
            {
                await state.Completion.ConfigureAwait(false);
            }

            _channels.Clear();
        }

        private async Task RunChannelAsync(ChannelState state, CancellationToken cancellationToken)
        {
            var reader = state.Reader;
            var batch = new List<PendingWrite>(MaxBatchSize);

            while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                batch.Clear();

                if (!reader.TryRead(out var first))
                {
                    continue;
                }

                batch.Add(first);

                if (_options.BatchWindowMs > 0)
                {
                    using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    window.CancelAfter(_options.BatchWindowMs);

                    try
                    {
                        while (batch.Count < MaxBatchSize && await reader.WaitToReadAsync(window.Token).ConfigureAwait(false))
                        {
                            while (batch.Count < MaxBatchSize && reader.TryRead(out var extra))
                            {
                                batch.Add(extra);
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // The window closed; commit what we have.
                    }
                }
                else
                {
                    while (batch.Count < MaxBatchSize && reader.TryRead(out var extra))
                    {
                        batch.Add(extra);
                    }
                }

                await CommitAsync(state, batch, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task CommitAsync(ChannelState state, List<PendingWrite> batch, CancellationToken cancellationToken)
        {
            try
            {
                await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

                if (state.NextSequence == 0)
                {
                    var channelId = batch[0].Message.ChannelId;
                    var max = await db.ChatMessages
                        .Where(m => m.ChannelId == channelId)
                        .Select(m => (long?)m.Sequence)
                        .MaxAsync(cancellationToken)
                        .ConfigureAwait(false);

                    state.NextSequence = (max ?? 0) + 1;
                }

                foreach (var item in batch)
                {
                    item.Message.Sequence = state.NextSequence++;
                    db.ChatMessages.Add(item.Message);
                }

                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                foreach (var item in batch)
                {
                    item.Completion.TrySetResult(item.Message);
                }
            }
            catch (Exception ex)
            {
                // The in-memory counter is now ahead of the database; force a re-read so the
                // next batch cannot create a gap.
                state.NextSequence = 0;

                _log.LogError(ex, "Failed to persist a chat batch of {Count} message(s).", batch.Count);
                foreach (var item in batch)
                {
                    item.Completion.TrySetException(ex);
                }
            }
        }

        private sealed class ChannelState
        {
            private readonly Channel<PendingWrite> _channel = Channel.CreateUnbounded<PendingWrite>(
                new UnboundedChannelOptions
                {
                    SingleReader = true,
                    SingleWriter = false,
                    AllowSynchronousContinuations = false,
                });

            private int _started;

            public long NextSequence;

            public ChannelWriter<PendingWrite> Writer => _channel.Writer;

            public ChannelReader<PendingWrite> Reader => _channel.Reader;

            public Task Completion { get; private set; } = Task.CompletedTask;

            public void EnsureStarted(ChatWritePipeline owner)
            {
                if (Interlocked.Exchange(ref _started, 1) == 1)
                {
                    return;
                }

                Completion = Task.Run(() => owner.RunChannelAsync(this, CancellationToken.None));
            }
        }

        private sealed class PendingWrite
        {
            public PendingWrite(ChatMessageEntity message, CancellationToken cancellationToken)
            {
                Message = message;
                CancellationToken = cancellationToken;
            }

            public ChatMessageEntity Message { get; }

            public CancellationToken CancellationToken { get; }

            public TaskCompletionSource<ChatMessageEntity> Completion { get; } =
                new TaskCompletionSource<ChatMessageEntity>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}

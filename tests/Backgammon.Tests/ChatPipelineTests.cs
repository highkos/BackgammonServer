using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Chat;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Backgammon.Server.Infrastructure;
using Backgammon.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backgammon.Tests
{
    public sealed class ChatRateLimiterTests
    {
        private static ChatRateLimiter Create(int perSecond = 1, int burst = 2, int perMinute = 100)
        {
            return new ChatRateLimiter(Options.Create(new ChatOptions
            {
                MaxMessagesPerChannelPerSecond = perSecond,
                ChannelBurst = burst,
                MaxMessagesPerMinute = perMinute,
            }));
        }

        [Fact]
        public void AllowsUpToBurstThenThrottles()
        {
            var limiter = Create(burst: 2);

            limiter.Enforce("p1", "room:lobby");
            limiter.Enforce("p1", "room:lobby");

            var error = Assert.Throws<GameException>(() => limiter.Enforce("p1", "room:lobby"));
            Assert.Equal(ErrorCode.ChatRateLimited, error.Code);
        }

        [Fact]
        public void BucketsAreIndependentPerChannel()
        {
            var limiter = Create(burst: 1);

            limiter.Enforce("p1", "room:lobby");
            limiter.Enforce("p1", "room:tr");

            Assert.Throws<GameException>(() => limiter.Enforce("p1", "room:lobby"));
        }

        [Fact]
        public void PerMinuteWindowIsEnforcedAcrossChannels()
        {
            var limiter = Create(perSecond: 100, burst: 100, perMinute: 3);

            limiter.Enforce("p1", "room:a");
            limiter.Enforce("p1", "room:b");
            limiter.Enforce("p1", "room:c");

            var error = Assert.Throws<GameException>(() => limiter.Enforce("p1", "room:d"));
            Assert.Equal(ErrorCode.ChatRateLimited, error.Code);
        }

        [Fact]
        public void ForgetClearsState()
        {
            var limiter = Create(burst: 1);

            limiter.Enforce("p1", "room:lobby");
            Assert.Throws<GameException>(() => limiter.Enforce("p1", "room:lobby"));

            limiter.Forget("p1");
            limiter.Enforce("p1", "room:lobby");
        }
    }

    public sealed class ChatWritePipelineTests
    {
        private static ChatMessageEntity Message(string channelId, string id)
        {
            return new ChatMessageEntity
            {
                Id = id,
                ChannelId = channelId,
                ChannelKind = ChatChannelKind.Room,
                SenderId = "p1",
                SenderDisplayName = "Player One",
                Content = "hello",
                ClientMessageId = id,
                CreatedAtUtc = DateTimeOffset.UtcNow,
            };
        }

        [Fact]
        public async Task AssignsGapFreeSequencesPerChannel()
        {
            await using var database = TestDatabase.Create();
            await using var pipeline = new ChatWritePipeline(
                database.Factory,
                Options.Create(new ChatOptions { BatchWindowMs = 0 }),
                NullLogger<ChatWritePipeline>.Instance);

            var first = await pipeline.AppendAsync(Message("room:a", "m1"), CancellationToken.None);
            var second = await pipeline.AppendAsync(Message("room:a", "m2"), CancellationToken.None);
            var other = await pipeline.AppendAsync(Message("room:b", "m3"), CancellationToken.None);

            Assert.Equal(1, first.Sequence);
            Assert.Equal(2, second.Sequence);
            Assert.Equal(1, other.Sequence);
        }

        [Fact]
        public async Task ConcurrentWritesOnOneChannelStayGapFree()
        {
            await using var database = TestDatabase.Create();
            await using var pipeline = new ChatWritePipeline(
                database.Factory,
                Options.Create(new ChatOptions { BatchWindowMs = 20 }),
                NullLogger<ChatWritePipeline>.Instance);

            var tasks = Enumerable.Range(0, 40)
                .Select(i => pipeline.AppendAsync(Message("room:a", "m" + i), CancellationToken.None))
                .ToArray();

            var stored = await Task.WhenAll(tasks);
            var sequences = stored.Select(s => s.Sequence).OrderBy(s => s).ToArray();

            Assert.Equal(Enumerable.Range(1, 40).Select(i => (long)i), sequences);

            await using var db = database.CreateContext();
            var persisted = await db.ChatMessages
                .Where(m => m.ChannelId == "room:a")
                .Select(m => m.Sequence)
                .OrderBy(s => s)
                .ToListAsync();

            Assert.Equal(40, persisted.Count);
            Assert.Equal(sequences, persisted);
        }

        [Fact]
        public async Task SequenceContinuesAfterRestart()
        {
            await using var database = TestDatabase.Create();

            await using (var first = new ChatWritePipeline(
                database.Factory,
                Options.Create(new ChatOptions { BatchWindowMs = 0 }),
                NullLogger<ChatWritePipeline>.Instance))
            {
                await first.AppendAsync(Message("room:a", "m1"), CancellationToken.None);
                await first.AppendAsync(Message("room:a", "m2"), CancellationToken.None);
            }

            await using var second = new ChatWritePipeline(
                database.Factory,
                Options.Create(new ChatOptions { BatchWindowMs = 0 }),
                NullLogger<ChatWritePipeline>.Instance);

            var next = await second.AppendAsync(Message("room:a", "m3"), CancellationToken.None);
            Assert.Equal(3, next.Sequence);
        }
    }
}

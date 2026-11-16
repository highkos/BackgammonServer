using System;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;

namespace Backgammon.Client
{
    /// <summary>
    /// UI-independent wrapper around <see cref="IChatHub"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Chat lives on its own hub connection (ADR-027), so a chat failure never disturbs a
    /// live match. The wrapper owns that connection and rebuilds it whenever
    /// <see cref="BackgammonClient.SessionEstablished"/> fires.
    /// </para>
    /// <para>
    /// Every callback is raised through <see cref="IDispatcher"/>, which is the only seam a
    /// Unity host has to implement to get onto the main thread.
    /// </para>
    /// </remarks>
    public sealed class ChatClient : Stage2HubClient<IChatHub, IChatHubReceiver>
    {
        public ChatClient(ClientOptions options, IDispatcher dispatcher)
            : base(options, dispatcher)
        {
        }

        /// <summary>A message was accepted on a channel this client is a member of.</summary>
        public event Action<ChatMessageDto>? MessageReceived;

        /// <summary>A message this client had already seen was hidden by moderation.</summary>
        public event Action<string, string>? MessageHidden;

        /// <summary>The member list of a joined room changed.</summary>
        public event Action<ChannelMembersDto>? MembersChanged;

        protected internal override IChatHubReceiver CreateReceiver() => new Receiver(this);

        /// <summary>First call after connecting; returns pending counters and the terms state.</summary>
        public Task<HelloResultDto> HelloAsync() => CallAsync(hub => hub.HelloAsync());

        /// <summary>Sends one message. Replaying the same <c>ClientMessageId</c> is idempotent.</summary>
        public Task<SendMessageResultDto> SendMessageAsync(SendMessageRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.SendMessageAsync(request));
        }

        /// <summary>Backfills messages after a sequence gap.</summary>
        public Task<GetMessagesResultDto> GetMessagesAsync(GetMessagesRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.GetMessagesAsync(request));
        }

        /// <summary>Joins a room channel and starts receiving its messages.</summary>
        public Task<ChannelMembersDto> JoinChannelAsync(JoinChannelRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.JoinChannelAsync(request));
        }

        /// <summary>Leaves a room channel.</summary>
        public Task LeaveChannelAsync(LeaveChannelRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.LeaveChannelAsync(request));
        }

        /// <summary>Lists the configured public rooms with live member counts.</summary>
        public Task<ChatRoomsDto> ListRoomsAsync() => CallAsync(hub => hub.ListRoomsAsync());

        /// <summary>Fetches direct messages that arrived while this client was offline.</summary>
        public Task<PendingMessagesResultDto> GetPendingMessagesAsync(GetPendingMessagesRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.GetPendingMessagesAsync(request));
        }

        private sealed class Receiver : IChatHubReceiver
        {
            private readonly ChatClient _owner;

            public Receiver(ChatClient owner) => _owner = owner;

            public void OnChatMessage(ChatMessageDto message)
            {
                if (message is null)
                {
                    return;
                }

                _owner.Dispatch(() => _owner.MessageReceived?.Invoke(message));
            }

            public void OnChatMessageHidden(string channelId, string messageId)
            {
                _owner.Dispatch(() => _owner.MessageHidden?.Invoke(channelId, messageId));
            }

            public void OnChannelMembersChanged(ChannelMembersDto members)
            {
                if (members is null)
                {
                    return;
                }

                _owner.Dispatch(() => _owner.MembersChanged?.Invoke(members));
            }
        }
    }
}

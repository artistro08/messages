using System.Globalization;
using System.Text;
using GMessages.Presentation.Messaging;

namespace GMessages.Presentation.Main;

/// <summary>
/// Keeps the open chat current with the live updates: new messages, typing, resyncs, changes to the conversation and
/// <see cref="Dispose"/>.
/// </summary>
public sealed partial class ChatViewModel
{
    private static readonly CompositeFormat TypingFormat = CompositeFormat.Parse(ChatCopy.TypingFormat);

    private void OnMessageArrived(object? sender, MessageArrivedEventArgs arrival)
    {
        ChatMessage message = arrival.Message;
        if (message.ConversationId != ConversationId)
        {
            return;
        }

        // A system line can start or stop the encryption, and thus the lock. Only the name change of a group shows as a
        // line.
        if (message.Kind == MessageKind.Tombstone)
        {
            IsEncrypted = _store.IsEncrypted(ConversationId);
            RefreshStatus(IsEncrypted, 0);
            if (ChatFormat.IsHiddenLine(message))
            {
                return;
            }
        }

        // Only a message new to this PC animates in. The phone also sends the recent history of a chat as live
        // messages, on a catch-up and after Start chat opens a chat. That history goes in with no animation, in time
        // order.
        MessageBubbleViewModel? bubble = FindBubble(message);
        if (bubble is not null)
        {
            bubble.Update(message);
            Index(bubble);
        }
        else
        {
            // After a trim, a message older than the oldest bubble is a reaction or a status on a trimmed message. The
            // store saved it, and the older page puts it back in its place. Catch-up history before a trim still goes
            // in above.
            if (_trimmed && _older is not null && Messages.Count > 0 && message.Time < Messages[0].SentAt)
            {
                return;
            }

            bubble = NewBubble(message);
            if (arrival.IsNew && !arrival.IsOld)
            {
                MarkNewIfShown(bubble);
            }

            int insertAt = Messages.Count;
            while (insertAt > 0 && Messages[insertAt - 1].Id.Length > 0 && Messages[insertAt - 1].SentAt > message.Time)
            {
                insertAt--;
            }

            Messages.Insert(insertAt, bubble);
        }

        RefreshAround(bubble);

        if (!message.FromMe && message.ParticipantId == _typingParticipant)
        {
            StopTyping();
        }

        // The user sees the message in the focused chat, so the chat marks it read on the phone.
        if (IsActive && !message.FromMe && message.Id.Length > 0)
        {
            _ = MarkReadAsync(message.Id);
        }
    }

    // The post can run after the chat closed. Then it does nothing.
    private void OnResynced(object? sender, EventArgs e) => _post(() =>
    {
        if (!_disposed)
        {
            _ = LoadAsync();
        }
    });

    // Each new message, mute and move of the conversation comes here. A property raises only when its value changes,
    // except after a rename or a new avatar, when every property raises.
    private void OnConversationChanged(object? sender, ConversationInfo conversation)
    {
        if (conversation.Id != ConversationId)
        {
            return;
        }

        bool couldMute             = CanMute;
        string previousPlaceholder = DraftPlaceholder;

        if (conversation.Name != Title || AvatarParts.Of(conversation) != _avatar)
        {
            ApplyConversation(conversation);
        }

        Conversation = conversation;

        if (previousPlaceholder != DraftPlaceholder)
        {
            Raise(nameof(DraftPlaceholder));
        }

        // The conversation from the phone also carries the encryption state.
        bool encrypted = _store.IsEncrypted(ConversationId);
        if (encrypted != IsEncrypted)
        {
            IsEncrypted = encrypted;
            RefreshStatus(encrypted, 0);
        }

        if (IsMuted != conversation.IsMuted)
        {
            IsMuted = conversation.IsMuted;
            Raise(nameof(IsMuted));
        }

        if (couldMute != CanMute)
        {
            Raise(nameof(CanMute));
        }

        // A participant joined, left or got a new name. The sender, the avatar and the reactions of each bubble change.
        if (!SameForBubbles(_bubblesFor, conversation))
        {
            RefreshBubbles();
        }
    }

    // A start shows the dots for 15 seconds at most. A stop hides them at once.
    private void OnTypingChanged(object? sender, TypingEventArgs typing)
    {
        if (typing.ConversationId != ConversationId)
        {
            return;
        }

        if (!typing.IsTyping)
        {
            StopTyping();
            return;
        }

        if (typing.ParticipantId != _typingParticipant)
        {
            ShowTyper(typing.ParticipantId);
        }

        _typingParticipant = typing.ParticipantId;
        _typingUntil       = _time.GetUtcNow() + TypingTimeout;
        IsTyping           = true;
        _typingTimer.Change(TypingTimeout, Timeout.InfiniteTimeSpan);
    }

    // Shows who types, with an avatar beside the dots. A group shows the avatar of the person, as beside their bubbles.
    // A one-on-one chat shows the avatar of the conversation, as in the header. Screen readers hear the name.
    private void ShowTyper(string participantId)
    {
        ConversationInfo? conversation = _store.Find(ConversationId);
        ParticipantInfo? typer         = conversation?.FindParticipant(participantId);
        string name                    = ChatFormat.SenderName(typer);
        TypingName                     = name.Length > 0 ? string.Format(CultureInfo.CurrentCulture, TypingFormat, name) : ChatCopy.Typing;

        if (conversation is { IsGroup: false })
        {
            AvatarParts avatar = AvatarParts.Of(conversation);
            TypingInitial      = avatar.Initial;
            TypingColor        = avatar.Color;
            TypingPhotoId      = avatar.PhotoId;
        }
        else
        {
            TypingInitial = ChatFormat.Initial(name);
            TypingColor   = AvatarParts.ColorOf(typer);
            TypingPhotoId = participantId;
        }

        Raise(nameof(TypingInitial));
        Raise(nameof(TypingColor));
        Raise(nameof(TypingPhotoId));
        Raise(nameof(TypingName));
    }

    // A start after the timer began moves the deadline. The post can run after Dispose disposed the timer.
    private void OnTypingTimeout()
    {
        if (!_disposed && _time.GetUtcNow() >= _typingUntil)
        {
            StopTyping();
        }
    }

    private void StopTyping()
    {
        _typingParticipant = string.Empty;
        IsTyping           = false;
        _typingTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private async Task MarkReadAsync(string messageId)
    {
        try
        {
            await _store.MarkReadAsync(ConversationId, messageId, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The phone learns it the next time that the chat opens unread.
            _store.LogFailure("mark read", ex);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _disposed = true;
        _store.MessageArrived      -= OnMessageArrived;
        _store.Resynced            -= OnResynced;
        _store.TypingChanged       -= OnTypingChanged;
        _store.ConversationChanged -= OnConversationChanged;
        _typingTimer.Dispose();
        _outgoing.Clear();
        Voice.Cancel();
    }
}

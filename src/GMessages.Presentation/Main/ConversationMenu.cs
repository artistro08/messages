using GMessages.Presentation.Messaging;
using GMessages.Protocol.Proto;

namespace GMessages.Presentation.Main;

/// <summary>
/// Names an item in the ⋮ menu of a conversation.
/// </summary>
public enum ConversationMenuItem
{
    /// <summary>Opens the Details dialog. Only the menu of the chat header has it.</summary>
    Details,

    /// <summary>Moves the conversation to Archived.</summary>
    Archive,

    /// <summary>Moves an archived conversation back to the inbox.</summary>
    Unarchive,

    /// <summary>Stops the notifications of the conversation.</summary>
    Mute,

    /// <summary>Starts the notifications of the conversation again.</summary>
    Unmute,

    /// <summary>
    /// Asks to block the conversation. The block also reports spam unless the user clears the check box.
    /// </summary>
    BlockAndReport,

    /// <summary>Unblocks the conversation.</summary>
    Unblock,

    /// <summary>Asks to delete the conversation with <see cref="ConversationAction.Delete"/>.</summary>
    MoveToTrash,
}

/// <summary>
/// Decides which items the ⋮ menu of a conversation offers.
/// </summary>
public static class ConversationMenu
{
    /// <summary>
    /// Lists the menu items for a conversation, in menu order.
    /// </summary>
    /// <remarks>
    /// Details shows only in the chat header. Archive shows for an active conversation. Unarchive shows for an archived
    /// or kept-archived conversation. <see cref="ConversationInfo.IsMuted"/> selects Mute or Unmute. Block &amp; report
    /// spam shows only for a one-on-one chat. The spam and blocked folders show no Mute and no Block. A conversation in
    /// the blocked folder offers Unblock. Move to trash always shows.
    /// </remarks>
    /// <param name="conversation">The conversation.</param>
    /// <param name="inHeader">True for the open chat's header menu, false for a list row's.</param>
    /// <returns>The items, in order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="conversation"/> is null.</exception>
    public static IReadOnlyList<ConversationMenuItem> For(ConversationInfo conversation, bool inHeader)
    {
        ArgumentNullException.ThrowIfNull(conversation);

        ConversationStatus status        = conversation.Status;
        bool spamOrBlocked               = status is ConversationStatus.SpamFolder or ConversationStatus.BlockedFolder;
        List<ConversationMenuItem> items = [];

        if (inHeader)
        {
            items.Add(ConversationMenuItem.Details);
        }

        if (status == ConversationStatus.Active)
        {
            items.Add(ConversationMenuItem.Archive);
        }
        else if (status is ConversationStatus.Archived or ConversationStatus.KeepArchived)
        {
            items.Add(ConversationMenuItem.Unarchive);
        }

        if (!spamOrBlocked)
        {
            items.Add(conversation.IsMuted ? ConversationMenuItem.Unmute : ConversationMenuItem.Mute);
        }

        if (!conversation.IsGroup && !spamOrBlocked)
        {
            items.Add(ConversationMenuItem.BlockAndReport);
        }
        else if (status == ConversationStatus.BlockedFolder)
        {
            items.Add(ConversationMenuItem.Unblock);
        }

        items.Add(ConversationMenuItem.MoveToTrash);

        return items;
    }
}

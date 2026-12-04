using System.ComponentModel;
using System.Globalization;
using GMessages.Presentation.Messaging;
using GMessages.Protocol.Proto;

namespace GMessages.Presentation.Main;

/// <summary>
/// Shows 1 message bubble in the chat.
/// </summary>
/// <remarks>
/// A change raises <see cref="PropertyChanged"/> 1 time for each property whose value it moved. Computed properties,
/// such as <see cref="HasPreview"/> and <see cref="ShowsStatusRow"/>, also raise. Thus <c>x:Bind</c> reads only those
/// bindings again. Call each member on the UI thread.
/// </remarks>
public sealed class MessageBubbleViewModel : INotifyPropertyChanged
{
    // The list holds each public property with its getter. A change compares them before and after, and raises only
    // the properties that moved. The empty name made x:Bind read all of the about 60 bindings of a bubble again on
    // each change. A new public property must go here too, and a test checks it.
    internal static readonly (string Name, Func<MessageBubbleViewModel, object?> Get)[] Watched =
    [
        (nameof(Id), bubble => bubble.Id),
        (nameof(TmpId), bubble => bubble.TmpId),
        (nameof(PartKey), bubble => bubble.PartKey),
        (nameof(ParticipantId), bubble => bubble.ParticipantId),
        (nameof(Text), bubble => bubble.Text),
        (nameof(DisplayText), bubble => bubble.DisplayText),
        (nameof(BodyText), bubble => bubble.BodyText),
        (nameof(HasBodyText), bubble => bubble.HasBodyText),
        (nameof(IsEmojiOnly), bubble => bubble.IsEmojiOnly),
        (nameof(FromMe), bubble => bubble.FromMe),
        (nameof(IsSystemLine), bubble => bubble.IsSystemLine),
        (nameof(SenderName), bubble => bubble.SenderName),
        (nameof(SenderColor), bubble => bubble.SenderColor),
        (nameof(HasSenderName), bubble => bubble.HasSenderName),
        (nameof(IsFirstInGroup), bubble => bubble.IsFirstInGroup),
        (nameof(IsLastInGroup), bubble => bubble.IsLastInGroup),
        (nameof(HasAvatarLane), bubble => bubble.HasAvatarLane),
        (nameof(ShowsAvatar), bubble => bubble.ShowsAvatar),
        (nameof(AvatarInitial), bubble => bubble.AvatarInitial),
        (nameof(AvatarPhotoId), bubble => bubble.AvatarPhotoId),
        (nameof(SentAt), bubble => bubble.SentAt),
        (nameof(Time), bubble => bubble.Time),
        (nameof(Stamp), bubble => bubble.Stamp),
        (nameof(HasStamp), bubble => bubble.HasStamp),
        (nameof(IsTimeShown), bubble => bubble.IsTimeShown),
        (nameof(IsNewest), bubble => bubble.IsNewest),
        (nameof(IsCaptionHidden), bubble => bubble.IsCaptionHidden),
        (nameof(IsFailed), bubble => bubble.IsFailed),
        (nameof(IsSending), bubble => bubble.IsSending),
        (nameof(IsRcs), bubble => bubble.IsRcs),
        (nameof(CanAct), bubble => bubble.CanAct),
        (nameof(ItemTypeName), bubble => bubble.ItemTypeName),
        (nameof(StatusText), bubble => bubble.StatusText),
        (nameof(StatusIcon), bubble => bubble.StatusIcon),
        (nameof(ShowsStatusRow), bubble => bubble.ShowsStatusRow),
        (nameof(ShowsLock), bubble => bubble.ShowsLock),
        (nameof(ShowsSmsLabel), bubble => bubble.ShowsSmsLabel),
        (nameof(ShowsCaptionDot), bubble => bubble.ShowsCaptionDot),
        (nameof(ReadBy), bubble => bubble.ReadBy),
        (nameof(ShowsReadBy), bubble => bubble.ShowsReadBy),
        (nameof(ReactionsText), bubble => bubble.ReactionsText),
        (nameof(HasReactions), bubble => bubble.HasReactions),
        (nameof(MyReaction), bubble => bubble.MyReaction),
        (nameof(HasMyReaction), bubble => bubble.HasMyReaction),
        (nameof(IsGroupChat), bubble => bubble.IsGroupChat),
        (nameof(ReplyToId), bubble => bubble.ReplyToId),
        (nameof(QuoteSender), bubble => bubble.QuoteSender),
        (nameof(QuoteText), bubble => bubble.QuoteText),
        (nameof(HasQuote), bubble => bubble.HasQuote),
        (nameof(QuoteMedia), bubble => bubble.QuoteMedia),
        (nameof(HasQuoteMedia), bubble => bubble.HasQuoteMedia),
        (nameof(ReplyChipText), bubble => bubble.ReplyChipText),
        (nameof(LinkUrl), bubble => bubble.LinkUrl),
        (nameof(Preview), bubble => bubble.Preview),
        (nameof(HasPreview), bubble => bubble.HasPreview),
        (nameof(PreviewFillsBubble), bubble => bubble.PreviewFillsBubble),
        (nameof(PreviewName), bubble => bubble.PreviewName),
        (nameof(Media), bubble => bubble.Media),
        (nameof(HasPhoto), bubble => bubble.HasPhoto),
        (nameof(HasFileCard), bubble => bubble.HasFileCard),
        (nameof(HasVideo), bubble => bubble.HasVideo),
        (nameof(FillsBubble), bubble => bubble.FillsBubble),
        (nameof(HasVoice), bubble => bubble.HasVoice),
        (nameof(HasMediaFile), bubble => bubble.HasMediaFile),
        (nameof(CanOpenMedia), bubble => bubble.CanOpenMedia),
        (nameof(IsMediaWaiting), bubble => bubble.IsMediaWaiting),
        (nameof(HasCopyText), bubble => bubble.HasCopyText),
        (nameof(IsLocalMedia), bubble => bubble.IsLocalMedia),
        (nameof(IsUploading), bubble => bubble.IsUploading),
        (nameof(NotSentText), bubble => bubble.NotSentText),
        (nameof(FileName), bubble => bubble.FileName),
        (nameof(Kind), bubble => bubble.Kind),
        (nameof(PhotoName), bubble => bubble.PhotoName),
        (nameof(VideoName), bubble => bubble.VideoName),
    ];

    private static readonly PropertyChangedEventArgs[] WatchedArgs = [.. Watched.Select(watched => new PropertyChangedEventArgs(watched.Name))];

    // The conversation tells which reaction is mine. Null means that it is not known.
    private ConversationInfo? _conversation;

    // The bubble keeps the reactions, so MyReaction can change when the conversation arrives.
    private IReadOnlyList<ReactionInfo> _reactions = [];

    // The bubble keeps the first link as sent, with its place in the text. The card replaces this link.
    private TextLink? _link;

    // Fill keeps the last message here. The full-size photo request needs it.
    private ChatMessage _message = null!;

    // MarkNew keeps its Environment.TickCount64 value here for TakeNew. The value 0 means no mark.
    private long _newAt;

    // A new bubble animates in only when it shows this soon after the add. A later scroll into view does not animate
    // it.
    private const long NewWindowMs = 1000;

    // A photo bubble has this height limit, and a speck of a photo grows to this size. Both are in effective pixels.
    private const double MaxPhotoHeight = 360;
    private const double MinPhotoSide   = 48;

    // A photo with no dimensions reserves a square with this side.
    private const double UnknownPhotoSide = 240;

    /// <summary>
    /// Creates the bubble from a message.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="conversation">
    /// The conversation of the message, which tells which reaction is mine, or null when not known.
    /// </param>
    public MessageBubbleViewModel(ChatMessage message, ConversationInfo? conversation = null)
    {
        ArgumentNullException.ThrowIfNull(message);

        _conversation = conversation;
        Fill(message);
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Gets the message ID, or empty until the phone has reported the message.</summary>
    public string Id { get; private set; } = string.Empty;

    /// <summary>Gets the temporary ID that the app made for the send, or empty.</summary>
    public string TmpId { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the end of the AutomationIds of the bubble: the message ID, or the temporary ID until the phone reports the
    /// message. It raises only when it changes, so the view builds the IDs again only then.
    /// </summary>
    public string PartKey => Id.Length > 0 ? Id : TmpId;

    /// <summary>Gets the participant ID of the sender.</summary>
    public string ParticipantId { get; private set; } = string.Empty;

    /// <summary>Gets the text, or the kind label, such as "Photo" or "Video", for a message with no text.</summary>
    public string Text { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the text as it shows: <see cref="Text"/> with text-style emoji in color. See
    /// <see cref="ChatFormat.WithColorEmoji"/>.
    /// </summary>
    public string DisplayText { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the text in the bubble: <see cref="DisplayText"/>, except while the preview card of the link shows. Then
    /// the card takes the place of the address of the link, by owner ruling R5-12.
    /// </summary>
    /// <remarks>
    /// Only that address goes, with the space that it leaves, so no double spaces or blank lines stay. Other links
    /// stay. The text is empty when the message was only the link. The <see cref="Text"/> of the message stays whole.
    /// The Copy of the bubble copies it, and screen readers read it through <see cref="ToString"/>.
    /// </remarks>
    public string BodyText { get; private set; } = string.Empty;

    /// <summary>Gets whether the bubble shows any text. A link alone shows only its card.</summary>
    public bool HasBodyText => BodyText.Length > 0;

    /// <summary>
    /// Gets whether the message is only emoji with no quote, as <see cref="ChatFormat.IsEmojiOnly"/> tells. The bubble
    /// then shows them big, with no fill or edge.
    /// </summary>
    /// <remarks><see cref="Fill"/> computes it 1 time for each message.</remarks>
    public bool IsEmojiOnly { get; private set; }

    /// <summary>Gets whether the owner sent the message.</summary>
    public bool FromMe { get; private set; }

    /// <summary>Gets the sender name on the first bubble of a received run in a group, else null.</summary>
    public string? SenderName { get; private set; }

    /// <summary>Gets the color of the sender name as opaque ARGB. It is the color of their letter circle.</summary>
    public uint SenderColor { get; private set; } = AvatarParts.FallbackColor;

    /// <summary>
    /// Gets whether <see cref="SenderName"/> is set. A binding skips its function when an argument is null.
    /// </summary>
    public bool HasSenderName => SenderName is not null;

    /// <summary>
    /// Gets whether the bubble starts its group. A group has 1 sender, with a few minutes between bubbles at most. The
    /// chat sets it.
    /// </summary>
    public bool IsFirstInGroup { get; private set; } = true;

    /// <summary>Gets whether the bubble ends its group. The chat sets it.</summary>
    public bool IsLastInGroup { get; private set; } = true;

    /// <summary>
    /// Gets whether the bubble keeps a lane on its left for the avatar of the sender. A received bubble in a group chat
    /// keeps it.
    /// </summary>
    public bool HasAvatarLane { get; private set; }

    /// <summary>
    /// Gets whether the avatar of the sender shows beside the bubble. The last bubble of a received group in a group
    /// chat shows it.
    /// </summary>
    public bool ShowsAvatar { get; private set; }

    /// <summary>Gets the avatar's letter while it shows, else empty.</summary>
    public string AvatarInitial { get; private set; } = string.Empty;

    /// <summary>Gets the participant whose photo covers the avatar while it shows, else empty.</summary>
    public string AvatarPhotoId { get; private set; } = string.Empty;

    /// <summary>Gets when the message was sent.</summary>
    public DateTimeOffset SentAt { get; private set; }

    /// <summary>Gets the time of day the message was sent.</summary>
    public string Time { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the time stamp that shows centered over the bubble, such as "Thursday · 7:08 PM", else empty. The chat sets
    /// it on the first bubble of the chat and on a bubble that follows a long gap. See
    /// <see cref="ChatFormat.StampTime"/>.
    /// </summary>
    public string Stamp { get; private set; } = string.Empty;

    /// <summary>Gets whether <see cref="Stamp"/> shows.</summary>
    public bool HasStamp => Stamp.Length > 0;

    /// <summary>
    /// Gets whether the time shows under the bubble. It stays hidden until a click on the bubble. See
    /// <see cref="ToggleTime"/>.
    /// </summary>
    public bool IsTimeShown { get; private set; }

    /// <summary>
    /// Gets whether this is the newest bubble of the chat, which shows the caption row until a click. The chat sets it.
    /// </summary>
    public bool IsNewest { get; private set; }

    /// <summary>Gets whether a click hid the caption row of the newest bubble. See <see cref="ToggleTime"/>.</summary>
    public bool IsCaptionHidden { get; private set; }

    /// <summary>Gets whether the send of the message failed.</summary>
    public bool IsFailed { get; private set; }

    /// <summary>Gets whether the send of the message is still in progress.</summary>
    public bool IsSending { get; private set; }

    /// <summary>Gets whether the message went over RCS chat, not SMS or MMS.</summary>
    public bool IsRcs { get; private set; }

    /// <summary>
    /// Gets whether the hover strip gives the bubble react, reply and its menu. The phone must have reported the
    /// message, and the bubble must not be a tombstone, a send in progress or failed.
    /// </summary>
    public bool CanAct => Id.Length > 0 && !IsSystemLine && !IsSending && !IsFailed;

    /// <summary>Gets the accessible item type of the bubble: "Chat message" for RCS, "Text message" for SMS.</summary>
    public string ItemTypeName => IsRcs ? ChatCopy.ChatMessage : ChatCopy.TextMessage;

    /// <summary>
    /// Gets the status of my newest bubble, such as "Sent", "Delivered" or "Read", or empty. The chat sets it, and the
    /// icon uses it as its accessible name.
    /// </summary>
    public string StatusText { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the delivery icon in the caption row when the newest bubble is mine: the clock during the send, else its
    /// status. A bubble sent as SMS gets no icon, and <see cref="ShowsSmsLabel"/> shows in its place.
    /// </summary>
    public MessageStatusIcon StatusIcon => !IsNewest || !FromMe ? MessageStatusIcon.None : IsSending ? MessageStatusIcon.Sending : StatusText.Length == 0 || !IsRcs ? MessageStatusIcon.None : Status switch
    {
        MessageStatusType.OutgoingDelivered => MessageStatusIcon.Delivered,
        MessageStatusType.OutgoingDisplayed => MessageStatusIcon.Read,
        _                                   => MessageStatusIcon.Sent,
    };

    /// <summary>
    /// Gets whether the caption row shows under the bubble. It shows only under the newest bubble of the chat, mine or
    /// received.
    /// </summary>
    /// <remarks>
    /// A failed send shows the retry link in its place, and a click can hide it. My bubble shows the time, the delivery
    /// icon and the lock. A received bubble shows the time and the lock.
    /// </remarks>
    public bool ShowsStatusRow => IsNewest && !IsFailed && !IsCaptionHidden;

    /// <summary>
    /// Gets whether the lock shows by the caption row or the clicked time. Each RCS bubble of an end-to-end encrypted
    /// chat shows it.
    /// </summary>
    public bool ShowsLock { get; private set; }

    /// <summary>
    /// Gets whether "SMS" shows in place of the delivery icon. My newest bubble shows it when it went as SMS or MMS,
    /// not RCS.
    /// </summary>
    public bool ShowsSmsLabel => IsNewest && FromMe && !IsRcs && !IsSending && StatusText.Length > 0;

    /// <summary>
    /// Gets whether the dot after the time in the caption row shows. It shows only when the delivery icon or "SMS"
    /// follows it. The lock alone follows the time with no dot, as under a clicked bubble.
    /// </summary>
    public bool ShowsCaptionDot => StatusIcon != MessageStatusIcon.None || ShowsSmsLabel;

    /// <summary>
    /// Gets the line of the phone that names who read my message in a group chat, such as "Read by Ann, Bob", or empty.
    /// A bare "Read" is empty, because the caption row already says it.
    /// </summary>
    public string ReadBy => IsGroupChat && FromMe && _message.ReadBy != ChatCopy.Read ? _message.ReadBy : string.Empty;

    /// <summary>
    /// Gets whether <see cref="ReadBy"/> shows under the bubble: under the caption row of the newest bubble, or under
    /// the time of a clicked bubble.
    /// </summary>
    public bool ShowsReadBy => ReadBy.Length > 0 && !IsFailed && (ShowsStatusRow || IsTimeShown);

    /// <summary>Gets the reaction chip text, such as "👍😂 3", or empty.</summary>
    public string ReactionsText { get; private set; } = string.Empty;

    /// <summary>Gets whether anyone reacted.</summary>
    public bool HasReactions => ReactionsText.Length > 0;

    /// <summary>Gets the emoji of my reaction, or null when I did not react.</summary>
    public string? MyReaction { get; private set; }

    /// <summary>Gets whether I reacted. A binding skips its function when an argument is null.</summary>
    public bool HasMyReaction => MyReaction is not null;

    /// <summary>Gets whether the bubble is in a group chat, where its reaction pill lists who reacted.</summary>
    public bool IsGroupChat => _conversation?.IsGroup == true;

    /// <summary>Gets the ID of the message that this message replies to, or empty.</summary>
    public string ReplyToId { get; private set; } = string.Empty;

    /// <summary>Gets the sender name of the quoted message. The chat sets it.</summary>
    public string QuoteSender { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the text of the quoted message, or "Original message" when it is not loaded. The chat sets it.
    /// </summary>
    public string QuoteText { get; private set; } = string.Empty;

    /// <summary>Gets whether the message replies to another message.</summary>
    public bool HasQuote => ReplyToId.Length > 0;

    /// <summary>
    /// Gets the photo, video, voice message or file of the quoted message, or null. The chat sets it.
    /// </summary>
    /// <remarks>
    /// The quote then shows its thumbnail or a file icon, and its <see cref="ChatFormat.MediaLabel"/> in
    /// <see cref="QuoteText"/>.
    /// </remarks>
    public MediaPart? QuoteMedia { get; private set; }

    /// <summary>Gets whether the quote shows the thumbnail or the icon of the quoted media.</summary>
    public bool HasQuoteMedia => QuoteMedia is not null;

    /// <summary>Gets the text of the reply chip: the media label for a photo, video or file, else the text.</summary>
    public string ReplyChipText => Media is { } media ? ChatFormat.MediaLabel(media) : DisplayText;

    /// <summary>Gets the first web link in the text, or null.</summary>
    public Uri? LinkUrl { get; private set; }

    /// <summary>Gets the preview card of the link, or null. The chat sets it after the fetch.</summary>
    public LinkPreview? Preview { get; private set; }

    /// <summary>Gets whether the preview card shows.</summary>
    public bool HasPreview => Preview is not null;

    /// <summary>
    /// Gets whether the preview card is all that the bubble shows: no text, quote, photo or video. The card is then the
    /// bubble, in the colors of its side, with no bubble fill around it.
    /// </summary>
    public bool PreviewFillsBubble => HasPreview && !HasBodyText && !HasQuote && !FillsBubble;

    /// <summary>
    /// Gets the accessible name of the preview card: the page title, then the host of the link. It is empty with no
    /// card.
    /// </summary>
    /// <remarks>
    /// The address is not in the text while the card shows. Thus Narrator still tells where the link goes.
    /// </remarks>
    public string PreviewName => Preview is null || LinkUrl is null ? string.Empty
        : Preview.Title.Length > 0 ? $"{Preview.Title}, {LinkUrl.Host}" : LinkUrl.Host;

    /// <summary>Gets the photo, video, voice message or file the message carries, or null.</summary>
    public MediaPart? Media { get; private set; }

    /// <summary>Gets whether the bubble shows a photo, received or sent.</summary>
    public bool HasPhoto { get; private set; }

    /// <summary>Gets whether the bubble shows a card for a file that is not a photo, video or voice message.</summary>
    public bool HasFileCard { get; private set; }

    /// <summary>
    /// Gets whether the bubble shows a video: its first frame with a play button. The video plays in place.
    /// </summary>
    public bool HasVideo { get; private set; }

    /// <summary>
    /// Gets whether a photo or a video fills the bubble from edge to edge, with no padding. The caption then has an
    /// inset under it.
    /// </summary>
    public bool FillsBubble => HasPhoto || HasVideo;

    /// <summary>
    /// Gets whether the bubble shows the player of a voice message, with play, the waveform and the length.
    /// </summary>
    public bool HasVoice { get; private set; }

    /// <summary>
    /// Gets whether the bubble shows a photo, a video, a card or a voice message, so its menu has Open and Save as.
    /// </summary>
    public bool HasMediaFile => HasPhoto || HasVideo || HasFileCard || HasVoice;

    /// <summary>
    /// Gets whether the photo or card can open in its default app, so its menu has Open.
    /// </summary>
    /// <remarks>
    /// A program, script or installer never opens, so its menu has only Save as. See <see cref="MediaStore.CanOpen"/>.
    /// </remarks>
    public bool CanOpenMedia => HasMediaFile && Media is { } media && MediaStore.CanOpen(media.Name, media.Mime);

    /// <summary>
    /// Gets whether the photo or video has only its small preview and waits for its file. Its menu then has no Open,
    /// Open with, Save as or Download.
    /// </summary>
    public bool IsMediaWaiting => Media is { IsWaitingForFile: true };

    /// <summary>
    /// Gets whether the bubble menu has Copy. A photo, video or file sent with no caption has no Copy, because its
    /// <see cref="Text"/> is only the kind label.
    /// </summary>
    public bool HasCopyText { get; private set; }

    /// <summary>
    /// Tells whether a focused bubble draws its own ring around its back. The owner asked for it on 2026-10-30.
    /// </summary>
    /// <remarks>
    /// Only focus from the keyboard or from code rings the bubble: Ctrl + j, the arrow keys or Tab. A click does not.
    /// With high contrast on, the bubble draws no ring. The system focus visual of the list shows in its place.
    /// </remarks>
    /// <param name="focused">True while the row of the bubble has focus.</param>
    /// <param name="byPointer">True when the focus came from a click or touch.</param>
    /// <param name="highContrast">True while the high contrast of Windows is on.</param>
    /// <returns>True when the ring shows.</returns>
    public static bool ShowsFocusRing(bool focused, bool byPointer, bool highContrast) => focused && !byPointer && !highContrast;

    /// <summary>
    /// Gets whether the bubble holds a file of mine with no upload yet. It holds until the echo from the phone brings
    /// the media ID.
    /// </summary>
    /// <remarks>
    /// The bubble shows the bytes of the attachment, and <see cref="ChatViewModel.SendAsync"/> sends them from here.
    /// </remarks>
    public bool IsLocalMedia => FromMe && Media is { MediaId.Length: 0, ThumbnailId.Length: 0, InlineData.Length: > 0 };

    /// <summary>Gets whether the upload spinner shows: a file of mine that still sends from here.</summary>
    public bool IsUploading => IsSending && IsLocalMedia;

    /// <summary>
    /// Gets the text of the retry link after a failed send. A photo or a file has its own text, and a text message has
    /// another.
    /// </summary>
    public string NotSentText => HasMediaFile ? ChatCopy.AttachSendFailed : ChatCopy.NotSentRetry;

    // Gives the caption that went with the media as the user typed it, or empty.
    internal string Caption => Media is null ? string.Empty : _message.Text;

    /// <summary>
    /// Gets the file name of the card: the name from the sender, or else the kind label, such as "Video" or "File".
    /// </summary>
    public string FileName => Media is { Name.Length: > 0 } media ? media.Name : ChatFormat.KindLabel(Kind);

    /// <summary>Gets the kind of message, such as Text, Photo, Video or File.</summary>
    public MessageKind Kind { get; private set; }

    /// <summary>Gets the accessible name of the photo: its caption, else "Photo".</summary>
    public string PhotoName => HasBodyText ? Text : ChatCopy.Photo;

    /// <summary>Gets the accessible name of the video frame and the viewer: the caption, else "Video".</summary>
    public string VideoName => HasBodyText ? Text : ChatCopy.Video;

    // The chat asks 1 time for each link, so the bubble keeps the link that got a preview request. The card of the
    // phone can come later in an update, so the bubble also keeps whether the request had that card.
    internal Uri? PreviewAskedFor { get; set; }

    internal bool PreviewAskedWithPhone { get; set; }

    // The card that the phone fetched for the link, or null.
    internal LinkPreviewData? PhonePreview => _message.PhonePreview;

    // The status line of the chat reads the delivery status from the phone.
    internal MessageStatusType Status { get; private set; }

    /// <summary>
    /// Gets whether the bubble is a system line, such as the name change of a group. The line is small, centered gray
    /// text with no bubble, and takes no reaction or reply.
    /// </summary>
    public bool IsSystemLine { get; private set; }

    /// <summary>
    /// Copies new details of the message into the bubble, such as an echo or a status change.
    /// </summary>
    /// <remarks>An empty ID or temporary ID in <paramref name="message"/> keeps the ID that the bubble has already.</remarks>
    /// <param name="message">The message.</param>
    public void Update(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        object?[]? before = Snapshot();
        Fill(message);
        RaiseChanges(before);
    }

    /// <summary>
    /// Gives the size that a photo bubble reserves before its image loads, so nothing moves when the image arrives.
    /// </summary>
    /// <remarks>
    /// The size is the <c>Dimensions</c> of the photo, scaled down to fit the width of the bubble and 360 px of height.
    /// The scale keeps the aspect. A photo never shows bigger than its own pixels, except a speck with both sides under
    /// 48 px. A speck grows to 48 px, so the user can see it and click it. Unknown dimensions reserve a 240 px square,
    /// or less when the bubble is narrower. The image then fills the square, cropped.
    /// </remarks>
    /// <param name="width">The width of the photo in pixels, or 0 when unknown.</param>
    /// <param name="height">The height of the photo in pixels, or 0 when unknown.</param>
    /// <param name="maxWidth">The largest width of the photo in the bubble, in effective pixels.</param>
    /// <returns>The width and height to reserve, in whole effective pixels.</returns>
    public static (double Width, double Height) PhotoSize(int width, int height, double maxWidth)
    {
        maxWidth = Math.Max(1, maxWidth);
        if (width <= 0 || height <= 0)
        {
            double side = Math.Floor(Math.Min(UnknownPhotoSide, maxWidth));
            return (side, side);
        }

        // A photo is never bigger than its own pixels. A sharp small photo is better than a blurry big photo, by owner
        // ruling. Only a speck under 48 px both ways grows to 48.
        double scale = Math.Min(Math.Min(maxWidth / width, MaxPhotoHeight / height), 1);
        if (Math.Max(width, height) < MinPhotoSide)
        {
            scale = MinPhotoSide / Math.Max(width, height);
        }

        return (Math.Max(1, Math.Floor(width * scale)), Math.Max(1, Math.Floor(height * scale)));
    }

    /// <summary>
    /// Gives the decode width of the full image of a photo, so the image fills its bubble sharply.
    /// </summary>
    /// <remarks>
    /// The bubble crops the image to fill its box with UniformToFill. An image can be wider in shape than the box.
    /// Unknown dimensions reserve a square, and a phone can report the sides of a rotated photo swapped. A decode to
    /// the width of the box then stretched the image to the height of the box, which caused the blur. Thus the decode
    /// is wide enough to cover the height of the box too. It is never wider than the pixels of the image, because a
    /// larger decode only blurs.
    /// </remarks>
    /// <param name="pixelWidth">
    /// The width of the image in pixels as it shows, after its orientation, or 0 when unknown.
    /// </param>
    /// <param name="pixelHeight">The height of the image in pixels, or 0 when unknown.</param>
    /// <param name="boxWidth">The width of the photo box, in effective pixels.</param>
    /// <param name="boxHeight">The height of the photo box, in effective pixels.</param>
    /// <returns>The decode width in effective pixels, or the width of the box when the image size is unknown.</returns>
    public static int FillDecodeWidth(int pixelWidth, int pixelHeight, double boxWidth, double boxHeight)
    {
        int box = (int)Math.Ceiling(Math.Max(1, boxWidth));
        if (pixelWidth <= 0 || pixelHeight <= 0)
        {
            return box;
        }

        double cover = Math.Max(boxWidth, boxHeight * pixelWidth / pixelHeight);
        return (int)Math.Max(1, Math.Min(pixelWidth, Math.Ceiling(cover)));
    }

    /// <summary>
    /// Tells 1 time whether the bubble animates in. It is true for a bubble that the chat added live and that shows
    /// within 1 second of the add.
    /// </summary>
    /// <remarks>
    /// The chat adds a bubble live when it sends it, or when it arrives in the open chat. The flag clears, so a
    /// recycled container never plays the animation again.
    /// </remarks>
    /// <returns>True the first time that a new bubble shows.</returns>
    public bool TakeNew()
    {
        bool isNew  = _newAt != 0 && Environment.TickCount64 - _newAt <= NewWindowMs;
        _newAt      = 0;
        return isNew;
    }

    /// <summary>
    /// Asks the phone for the full-size photo when only its thumbnail came. See
    /// <see cref="MediaStore.RequestFullSizeAsync"/>.
    /// </summary>
    /// <param name="media">The media store.</param>
    /// <param name="again">True to ask again after an earlier request, as a retry when the photo never came.</param>
    /// <returns>A task that completes when the phone accepted the request, or at once when nothing is asked.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="media"/> is null.</exception>
    /// <exception cref="MessagingUnavailableException">Not connected.</exception>
    public Task RequestFullSizeAsync(MediaStore media, bool again = false)
    {
        ArgumentNullException.ThrowIfNull(media);

        return media.RequestFullSizeAsync(_message, again);
    }

    /// <summary>
    /// Gives the text, followed by the "Not sent" note when the send failed.
    /// </summary>
    /// <remarks>
    /// A XAML list item reads the <c>ToString()</c> of its item as its UI Automation name. Thus screen readers hear
    /// this text.
    /// </remarks>
    /// <returns>The text for screen readers.</returns>
    public override string ToString() => IsFailed ? $"{Text}, {NotSentText}" : Text;

    /// <summary>
    /// Shows or hides the time under the bubble when the user clicks it. On the newest bubble, it shows or hides the
    /// caption row in its place.
    /// </summary>
    public void ToggleTime()
    {
        object?[]? before = Snapshot();
        if (IsNewest)
        {
            IsCaptionHidden = !IsCaptionHidden;
        }
        else
        {
            IsTimeShown = !IsTimeShown;
        }

        RaiseChanges(before);
    }

    /// <summary>
    /// Lists who reacted, for the reaction pill of a group chat. The list has 1 row for each person and each emoji.
    /// </summary>
    /// <remarks>
    /// The emoji come in the order of <see cref="ChatFormat.RankedEmoji"/>, and the people in the order of the phone.
    /// My own reaction reads <see cref="ChatCopy.You"/>. The participants of the conversation give the names of the
    /// others: the full name, else the first name, else the number. The list leaves out a person with none of those,
    /// or a person not in the conversation. Thus a raw participant ID never shows.
    /// </remarks>
    /// <returns>The rows, or empty when nobody reacted.</returns>
    public IReadOnlyList<(string Emoji, string Name)> Reactors()
    {
        List<(string Emoji, string Name)> rows = [];
        foreach (string emoji in ChatFormat.RankedEmoji(_reactions))
        {
            foreach (string participantId in _reactions.Where(reaction => reaction.Emoji == emoji).SelectMany(reaction => reaction.ParticipantIds))
            {
                string name = _conversation?.IsMine(participantId) == true
                    ? ChatCopy.You
                    : NameOf(_conversation?.FindParticipant(participantId));
                if (name.Length > 0)
                {
                    rows.Add((emoji, name));
                }
            }
        }

        return rows;
    }

    private static string NameOf(ParticipantInfo? participant) =>
        ChatFormat.SenderName(participant) is { Length: > 0 } name ? name : participant?.Number ?? string.Empty;

    // A bubble made before the store had its conversation learns which reaction is mine.
    internal void SetConversation(ConversationInfo? conversation)
    {
        if (conversation is null || ReferenceEquals(_conversation, conversation))
        {
            return;
        }

        object?[]? before = Snapshot();
        _conversation     = conversation;
        MyReaction        = FindMyReaction();
        RaiseChanges(before);
    }

    // The newest bubble shows the caption row. A bubble that is no longer the newest forgets a click that hid the row.
    // A bubble that becomes the newest forgets a click that showed its time. Else a hide of the caption shows the
    // footer time.
    internal void SetStatus(bool isNewest, string text, bool showsLock)
    {
        bool hidden     = isNewest && IsCaptionHidden;
        bool timeShown  = !isNewest && IsTimeShown;
        if (IsNewest == isNewest && StatusText == text && ShowsLock == showsLock && IsCaptionHidden == hidden && IsTimeShown == timeShown)
        {
            return;
        }

        object?[]? before = Snapshot();
        IsNewest          = isNewest;
        IsCaptionHidden   = hidden;
        IsTimeShown       = timeShown;
        StatusText        = text;
        ShowsLock         = showsLock;
        RaiseChanges(before);
    }

    // Sets the place of the bubble in its group. In a group chat, the name shows over the first bubble and the avatar
    // beside the last. The stamp shows centered over the bubble when it is not empty.
    internal void SetGroup(bool first, bool last, bool avatarLane, string? senderName, uint senderColor, string avatarInitial, string avatarPhotoId, string stamp = "")
    {
        bool showsAvatar = avatarLane && last;
        string initial   = showsAvatar ? avatarInitial : string.Empty;
        string photoId   = showsAvatar ? avatarPhotoId : string.Empty;
        if (IsFirstInGroup == first && IsLastInGroup == last && HasAvatarLane == avatarLane && SenderName == senderName && SenderColor == senderColor
            && AvatarInitial == initial && AvatarPhotoId == photoId && Stamp == stamp)
        {
            return;
        }

        object?[]? before = Snapshot();
        IsFirstInGroup    = first;
        IsLastInGroup     = last;
        HasAvatarLane     = avatarLane;
        ShowsAvatar       = showsAvatar;
        SenderName        = senderName;
        SenderColor       = senderColor;
        AvatarInitial     = initial;
        AvatarPhotoId     = photoId;
        Stamp             = stamp;
        RaiseChanges(before);
    }

    // The quote shows text-style emoji in color, as the bubble does. Quoted media shows its label in place of the text,
    // with its thumbnail. The same media again changes nothing, also when an update brings it as a new part.
    internal void SetQuote(string sender, string text, MediaPart? media = null)
    {
        string shown = media is null ? ChatFormat.WithColorEmoji(text) : ChatFormat.MediaLabel(media);
        bool same    = media is null ? QuoteMedia is null
            : QuoteMedia is { } quoted && quoted.MediaId == media.MediaId && quoted.ThumbnailId == media.ThumbnailId && quoted.Kind == media.Kind && quoted.Name == media.Name;
        if (QuoteSender == sender && QuoteText == shown && same)
        {
            return;
        }

        object?[]? before = Snapshot();
        QuoteSender       = sender;
        QuoteText         = shown;
        QuoteMedia        = media;
        RaiseChanges(before);
    }

    internal void SetPreview(LinkPreview preview)
    {
        if (ReferenceEquals(Preview, preview))
        {
            return;
        }

        object?[]? before = Snapshot();
        Preview           = preview;
        BodyText          = BodyOf(Text, DisplayText, _link, preview);
        RaiseChanges(before);
    }

    // The chat added the bubble live, so the bubble animates in when it first shows.
    internal void MarkNew() => _newAt = Environment.TickCount64;

    internal void MarkFailed()
    {
        object?[]? before = Snapshot();
        IsFailed          = true;
        IsSending         = false;
        RaiseChanges(before);
    }

    internal void MarkSending(string tmpId)
    {
        object?[]? before = Snapshot();
        TmpId             = tmpId;
        IsFailed          = false;
        IsSending         = true;
        RaiseChanges(before);
    }

    // Gives the watched values before a change. With no view that listens, as for a bubble off screen, it gives null
    // and reads nothing.
    private object?[]? Snapshot()
    {
        if (PropertyChanged is null)
        {
            return null;
        }

        var values = new object?[Watched.Length];
        for (int i = 0; i < Watched.Length; i++)
        {
            values[i] = Watched[i].Get(this);
        }

        return values;
    }

    private void RaiseChanges(object?[]? before)
    {
        if (before is null)
        {
            return;
        }

        for (int i = 0; i < Watched.Length; i++)
        {
            if (!Equals(before[i], Watched[i].Get(this)))
            {
                PropertyChanged?.Invoke(this, WatchedArgs[i]);
            }
        }
    }

    private void Fill(ChatMessage message)
    {
        bool hasMedia = message.Media is not null;
        Id            = message.Id.Length > 0 ? message.Id : Id;
        TmpId         = message.TmpId.Length > 0 ? message.TmpId : TmpId;
        ParticipantId = message.ParticipantId;
        Text          = ChatFormat.ShownText(message);
        DisplayText   = ChatFormat.WithColorEmoji(Text);
        FromMe        = message.FromMe;
        SentAt        = message.Time;
        Time          = message.Time.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
        IsFailed      = message.IsFailed;
        IsSending     = message.Status == MessageStatusType.OutgoingSending;
        Status        = message.Status;
        IsSystemLine  = message.Kind == MessageKind.Tombstone;
        IsRcs         = message.IsRcs;
        ReactionsText = ChatFormat.ReactionSummary(message.Reactions);
        _reactions    = message.Reactions;
        MyReaction    = FindMyReaction();
        ReplyToId     = message.ReplyToId;
        _link         = message.Kind == MessageKind.Text ? LinkPreviewer.FirstTextLink(message.Text) : null;
        LinkUrl       = _link?.Url;
        Preview       = Preview?.Url == LinkUrl ? Preview : null;
        _message      = message;
        Kind          = message.Kind;
        Media         = KeepSent(message.Media, Media) ?? KeepSize(message.Media, Media);
        HasPhoto      = hasMedia && message.Kind == MessageKind.Photo;
        HasVideo      = hasMedia && message.Kind == MessageKind.Video;
        HasFileCard   = hasMedia && message.Kind == MessageKind.File;
        HasVoice      = hasMedia && message.Kind == MessageKind.Audio;
        HasCopyText   = !hasMedia || message.Text.Length > 0;
        IsEmojiOnly   = message.Kind == MessageKind.Text && !HasQuote && ChatFormat.IsEmojiOnly(Text);

        // A photo, card or voice message shows only its caption under it, not the kind label.
        BodyText      = HasMediaFile && message.Text.Length == 0 ? string.Empty : BodyOf(Text, DisplayText, _link, Preview);
    }

    // The echo of a photo sent from here can first carry only a small preview. The bubble then keeps the sent bytes, so
    // the photo stays sharp and its menu works, until the echo with the file comes. The kept part takes the part ID of
    // the echo. A video does not keep its bytes, which can be 100 MB; it waits for its file a few seconds. Null
    // otherwise.
    private static MediaPart? KeepSent(MediaPart? incoming, MediaPart? known) =>
        incoming is { IsWaitingForFile: true, Kind: MessageKind.Photo } && known is { IsWholeInline: true }
            ? known with { ActionMessageId = incoming.ActionMessageId }
            : null;

    // An upload carries no dimensions, so its echo keeps the dimensions of the picked photo. Thus the sent photo keeps
    // its shape.
    private static MediaPart? KeepSize(MediaPart? incoming, MediaPart? known) =>
        incoming is { Width: 0, Height: 0 } && known is { Width: > 0, Height: > 0 }
            ? incoming with { Width = known.Width, Height = known.Height }
            : incoming;

    // Gives the text of the bubble, with no card link while the card shows. The space on each side of the address also
    // goes. The 2 sides join with 1 space, or with 1 line break when a side was its own line. Before punctuation, they
    // join with nothing: "see https://x.com, ok" reads "see, ok".
    private static string BodyOf(string text, string displayText, TextLink? link, LinkPreview? preview)
    {
        if (preview is null || link is not { } cardLink)
        {
            return displayText;
        }

        string before = text[..cardLink.Start].TrimEnd(' ', '\t');
        string after  = text[(cardLink.Start + cardLink.Length)..].TrimStart(' ', '\t');
        bool lineEnd  = before.EndsWith('\n');
        bool lineNew  = after.StartsWith('\n') || after.StartsWith("\r\n", StringComparison.Ordinal);

        // A line that was only the link goes with its line break.
        if (lineEnd && lineNew)
        {
            after = after[(after[0] == '\r' ? 2 : 1)..];
        }

        string joint = before.Length == 0 || after.Length == 0 || lineEnd || lineNew || char.IsPunctuation(after[0]) ? string.Empty : " ";
        return ChatFormat.WithColorEmoji((before + joint + after).Trim());
    }

    private string? FindMyReaction() =>
        _reactions.FirstOrDefault(reaction => reaction.ParticipantIds.Any(id => _conversation?.IsMine(id) == true))?.Emoji;
}

using GMessages.Presentation.Main;
using GMessages.Presentation.Messaging;
using GMessages.Protocol.Proto;

namespace GMessages.Presentation.Tests.Main;

[TestClass]
public sealed class MessageBubbleViewModelTests
{
    private const string Like  = "\U0001F44D";
    private const string Laugh = "\U0001F602";

    private static ChatMessage Message(string text = "hi", params ReactionInfo[] reactions) =>
        new("m1", string.Empty, "c1", "p2", DateTimeOffset.UnixEpoch, false, MessageKind.Text, text, MessageStatusType.IncomingComplete)
        {
            Reactions = reactions,
            IsRcs     = true,
        };

    private static ConversationInfo Conversation(string defaultOutgoingId = "me1") =>
        new("c1", "Ann", false, ConversationStatus.Active, false, false, DateTimeOffset.UnixEpoch, string.Empty, false, string.Empty,
            [new ParticipantInfo("me1", "Me", "Me", string.Empty, true, null), new ParticipantInfo("p2", "Ann", "Ann", string.Empty, false, null)],
            defaultOutgoingId, "m1");

    [TestMethod]
    public void Bubble_MyReaction_FromMeParticipant()
    {
        var bubble = new MessageBubbleViewModel(Message("hi", new ReactionInfo(Laugh, ["p2"]), new ReactionInfo(Like, ["me1"])), Conversation());

        Assert.AreEqual(Like, bubble.MyReaction);
        Assert.IsTrue(bubble.HasMyReaction);
        Assert.IsTrue(bubble.HasReactions);
        Assert.AreEqual(Laugh + Like + " 2", bubble.ReactionsText);
    }

    [TestMethod]
    public void Bubble_MyReaction_FromDefaultOutgoingId()
    {
        var bubble = new MessageBubbleViewModel(Message("hi", new ReactionInfo(Like, ["sim2"])), Conversation("sim2"));

        Assert.AreEqual(Like, bubble.MyReaction);
    }

    [TestMethod]
    public void Bubble_NoConversation_NoMyReaction()
    {
        var bubble = new MessageBubbleViewModel(Message("hi", new ReactionInfo(Like, ["me1"])));

        Assert.IsNull(bubble.MyReaction);
        Assert.IsFalse(bubble.HasMyReaction);
        Assert.IsTrue(bubble.HasReactions);
    }

    [TestMethod]
    public void Bubble_ItemTypeName_RcsOrSms()
    {
        Assert.AreEqual(ChatCopy.ChatMessage, new MessageBubbleViewModel(Message()).ItemTypeName);
        Assert.AreEqual(ChatCopy.TextMessage, new MessageBubbleViewModel(Message() with { IsRcs = false }).ItemTypeName);
    }

    /// <summary>
    /// Emoji alone show big with no bubble, as issue #11 asks. A reply keeps its bubble, which holds the quote.
    /// </summary>
    [TestMethod]
    public void Bubble_IsEmojiOnly_TextWithoutQuote()
    {
        Assert.IsTrue(new MessageBubbleViewModel(Message(Like + Laugh)).IsEmojiOnly);
        Assert.IsFalse(new MessageBubbleViewModel(Message("hi " + Like)).IsEmojiOnly);
        Assert.IsFalse(new MessageBubbleViewModel(Message(Like) with { ReplyToId = "m0" }).IsEmojiOnly);
    }

    [TestMethod]
    public void Bubble_LinkUrl_FirstWebLink()
    {
        Assert.AreEqual(new Uri("https://example.com/a"), new MessageBubbleViewModel(Message("see https://example.com/a and http://b.example")).LinkUrl);
        Assert.IsNull(new MessageBubbleViewModel(Message("no link here")).LinkUrl);
    }

    /// <summary>
    /// The card shows alone only for a message that is the link alone. Text around the link keeps the whole message,
    /// link included. Issue #72.
    /// </summary>
    [TestMethod]
    [DataRow("check this https://x.com", "check this https://x.com", DisplayName = "A link at the end")]
    [DataRow("see https://x.com/a today", "see https://x.com/a today", DisplayName = "A link in the middle")]
    [DataRow("https://x.com", "", DisplayName = "Only a link")]
    [DataRow(" https://x.com\n", "", DisplayName = "Only a link, with space around it")]
    [DataRow("\r\nhttps://www.x.com/a\r\n", "", DisplayName = "Only a www. link, with line breaks around it")]
    [DataRow("https://x.com/page.", "", DisplayName = "Only a link, with a period after it")]
    [DataRow("(https://x.com)", "", DisplayName = "Only a link, in brackets")]
    [DataRow("​https://x.com", "", DisplayName = "Only a link, after a zero-width space")]
    [DataRow("https://x.com and https://y.com", "https://x.com and https://y.com", DisplayName = "Two links")]
    [DataRow("see https://x.com, ok", "see https://x.com, ok", DisplayName = "Punctuation after it")]
    [DataRow("top\nhttps://x.com\nbottom", "top\nhttps://x.com\nbottom", DisplayName = "A line of its own")]
    public void BodyText_WithPreview_KeepsTextWithTheLink(string text, string expected)
    {
        var bubble = new MessageBubbleViewModel(Message(text));
        Assert.AreEqual(text, bubble.BodyText, "Without a card the text shows whole.");

        bubble.SetPreview(new LinkPreview(bubble.LinkUrl!, "Title", "x.com", null));

        Assert.AreEqual(expected, bubble.BodyText);
        Assert.AreEqual(expected.Length > 0, bubble.HasBodyText);
        Assert.AreEqual(text, bubble.Text, "The message's own text stays whole.");
        Assert.AreEqual(text, bubble.ToString(), "Screen readers hear the whole text.");
    }

    [TestMethod]
    public void BodyText_NoPreview_Unchanged()
    {
        var bubble = new MessageBubbleViewModel(Message("see https://x.com today"));

        Assert.AreEqual("see https://x.com today", bubble.BodyText);
        Assert.IsTrue(bubble.HasBodyText);
        Assert.AreEqual(string.Empty, bubble.PreviewName);
    }

    [TestMethod]
    public void BodyText_PreviewArrivesLater_RaisesOnlyTheCard()
    {
        var bubble          = new MessageBubbleViewModel(Message("see https://x.com today"));
        List<string?> names = [];
        bubble.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        bubble.SetPreview(new LinkPreview(bubble.LinkUrl!, "Title", "x.com", null));

        Assert.AreEqual("see https://x.com today", bubble.BodyText);
        CollectionAssert.AreEquivalent(
            new[] { nameof(bubble.Preview), nameof(bubble.HasPreview), nameof(bubble.PreviewName) },
            names,
            "Only what the card changed is raised, by name (the deferred card loads on HasPreview).");
    }

    /// <summary>
    /// Every public property is watched, so a change raises it by name. A property left out never updates its binding.
    /// </summary>
    [TestMethod]
    public void Watched_CoversEveryPublicProperty()
    {
        string[] properties = [.. typeof(MessageBubbleViewModel)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(p => p.Name)];

        CollectionAssert.AreEquivalent(properties, MessageBubbleViewModel.Watched.Select(w => w.Name).ToArray());
    }

    /// <summary>
    /// The echo of the phone for a sent message raises only what moved. This is the ID, the sending state and what
    /// follows from them. The echo never raises the empty name, which reads every binding again.
    /// </summary>
    [TestMethod]
    public void Update_Echo_RaisesOnlyWhatChanged()
    {
        var sending = new ChatMessage(string.Empty, "tmp1", "c1", "me1", DateTimeOffset.UnixEpoch, true, MessageKind.Text, "hi", MessageStatusType.OutgoingSending);
        var bubble  = new MessageBubbleViewModel(sending, Conversation());
        bubble.SetStatus(true, "Sending", false);
        List<string?> names = [];
        bubble.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        bubble.Update(sending with { Id = "m9", Status = MessageStatusType.OutgoingDelivered });

        CollectionAssert.IsSubsetOf(new[] { nameof(bubble.Id), nameof(bubble.PartKey), nameof(bubble.IsSending), nameof(bubble.CanAct), nameof(bubble.StatusIcon) }, names);
        CollectionAssert.DoesNotContain(names, string.Empty);
        CollectionAssert.DoesNotContain(names, nameof(bubble.Text));
        CollectionAssert.DoesNotContain(names, nameof(bubble.HasPhoto));
    }

    /// <summary>
    /// My newest message sent as SMS says "SMS" in place of the delivery icon. A message sent as RCS keeps its icon.
    /// </summary>
    [TestMethod]
    public void SentAsSms_SaysSms_NotTheIcon()
    {
        var sent    = new ChatMessage("m1", string.Empty, "c1", "me1", DateTimeOffset.UnixEpoch, true, MessageKind.Text, "hi", MessageStatusType.OutgoingDelivered);
        var sms     = new MessageBubbleViewModel(sent with { IsRcs = false });
        var rcs     = new MessageBubbleViewModel(sent with { IsRcs = true });
        var sending = new MessageBubbleViewModel(sent with { IsRcs = false, Status = MessageStatusType.OutgoingSending });
        sms.SetStatus(true, ChatCopy.Delivered, false);
        rcs.SetStatus(true, ChatCopy.Delivered, false);
        sending.SetStatus(true, "Sending", false);

        Assert.IsTrue(sms.ShowsSmsLabel);
        Assert.AreEqual(MessageStatusIcon.None, sms.StatusIcon);
        Assert.IsTrue(sms.ShowsCaptionDot);
        Assert.IsFalse(rcs.ShowsSmsLabel);
        Assert.AreEqual(MessageStatusIcon.Delivered, rcs.StatusIcon);

        Assert.IsFalse(sending.ShowsSmsLabel);
        Assert.AreEqual(MessageStatusIcon.Sending, sending.StatusIcon);
    }

    /// <summary>
    /// The newest received bubble of an encrypted chat shows the time and the lock with no dot, as a clicked bubble
    /// does. Issue #71.
    /// </summary>
    [TestMethod]
    public void NewestReceived_Encrypted_NoCaptionDot()
    {
        var bubble = new MessageBubbleViewModel(Message());
        bubble.SetStatus(true, string.Empty, true);

        Assert.IsTrue(bubble.ShowsStatusRow);
        Assert.IsTrue(bubble.ShowsLock);
        Assert.AreEqual(MessageStatusIcon.None, bubble.StatusIcon);
        Assert.IsFalse(bubble.ShowsCaptionDot);
    }

    /// <summary>
    /// A failed send raises what shows the retry footer and hides the caption row.
    /// </summary>
    [TestMethod]
    public void MarkFailed_RaisesFooterAndCaptionRow()
    {
        var bubble = new MessageBubbleViewModel(new ChatMessage(string.Empty, "tmp1", "c1", "me1", DateTimeOffset.UnixEpoch, true, MessageKind.Text, "hi", MessageStatusType.OutgoingSending));
        bubble.SetStatus(true, string.Empty, false);
        List<string?> names = [];
        bubble.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        bubble.MarkFailed();

        CollectionAssert.IsSubsetOf(new[] { nameof(bubble.IsFailed), nameof(bubble.IsSending), nameof(bubble.ShowsStatusRow) }, names);
    }

    [TestMethod]
    public void BodyText_EchoKeepsPreview_LinkOnlyStaysCardAlone()
    {
        var bubble = new MessageBubbleViewModel(Message("https://x.com"));
        bubble.SetPreview(new LinkPreview(bubble.LinkUrl!, "Title", "x.com", null));

        bubble.Update(Message("https://x.com"));

        Assert.AreEqual(string.Empty, bubble.BodyText);
        Assert.IsTrue(bubble.HasPreview);
    }

    [TestMethod]
    public void BodyText_WithPreview_ShowsColorEmoji()
    {
        var bubble = new MessageBubbleViewModel(Message("hi ☺ https://x.com"));

        bubble.SetPreview(new LinkPreview(bubble.LinkUrl!, "Title", "x.com", null));

        Assert.AreEqual("hi ☺️ https://x.com", bubble.BodyText);
    }

    [TestMethod]
    public void PreviewName_TitleThenHost()
    {
        var bubble = new MessageBubbleViewModel(Message("see https://www.x.com/a"));

        bubble.SetPreview(new LinkPreview(bubble.LinkUrl!, "A Page", "x.com", null));
        Assert.AreEqual("A Page, www.x.com", bubble.PreviewName);

        bubble.SetPreview(new LinkPreview(bubble.LinkUrl!, string.Empty, "x.com", null));
        Assert.AreEqual("www.x.com", bubble.PreviewName);
    }

    private static ConversationInfo Group() =>
        new("c1", "Team", true, ConversationStatus.Active, false, false, DateTimeOffset.UnixEpoch, string.Empty, false, string.Empty,
            [
                new ParticipantInfo("me1", "Me", "Me", string.Empty, true, null),
                new ParticipantInfo("p-bo", "Bo Park", "Bo", string.Empty, false, "+1 555-0002"),
                new ParticipantInfo("p-cy", string.Empty, "Cy", string.Empty, false, "+1 555-0003"),
                new ParticipantInfo("p-dee", string.Empty, string.Empty, string.Empty, false, "+1 555-0004"),
                new ParticipantInfo("p-none", string.Empty, string.Empty, string.Empty, false, null),
            ],
            "me1", "m1");

    [TestMethod]
    public void Reactors_MeShowsYou()
    {
        var bubble = new MessageBubbleViewModel(Message("hi", new ReactionInfo(Like, ["me1"])), Group());

        CollectionAssert.AreEqual(new[] { (Like, ChatCopy.You) }, bubble.Reactors().ToArray());
        Assert.IsTrue(bubble.IsGroupChat);
    }

    [TestMethod]
    public void Reactors_UnknownOrNamelessSkipped()
    {
        var bubble = new MessageBubbleViewModel(Message("hi", new ReactionInfo(Like, ["p-ghost", "p-none", "p-bo"])), Group());

        CollectionAssert.AreEqual(new[] { (Like, "Bo Park") }, bubble.Reactors().ToArray());
    }

    [TestMethod]
    public void Reactors_NameFallbacks_FullFirstNumber()
    {
        var bubble = new MessageBubbleViewModel(Message("hi", new ReactionInfo(Like, ["p-bo", "p-cy", "p-dee"])), Group());

        CollectionAssert.AreEqual(new[] { (Like, "Bo Park"), (Like, "Cy"), (Like, "+1 555-0004") }, bubble.Reactors().ToArray());
    }

    [TestMethod]
    public void Reactors_OrderedAsThePillRanksEmoji()
    {
        var bubble = new MessageBubbleViewModel(
            Message("hi", new ReactionInfo(Laugh, ["p-cy"]), new ReactionInfo(Like, ["p-bo", "me1"])), Group());

        CollectionAssert.AreEqual(new[] { (Like, "Bo Park"), (Like, ChatCopy.You), (Laugh, "Cy") }, bubble.Reactors().ToArray());
        Assert.AreEqual(Like + Laugh + " 3", bubble.ReactionsText);
    }

    /// <summary>
    /// My read message in a group shows who read it under the newest bubble and under a clicked bubble. A one-on-one
    /// chat and a received message show no line.
    /// </summary>
    [TestMethod]
    public void ReadBy_GroupOnly_NewestOrClicked()
    {
        ChatMessage mine = Message() with { ParticipantId = "me1", FromMe = true, Status = MessageStatusType.OutgoingDisplayed, IsRcs = true, ReadBy = "Read by Bo, Cy" };
        var bubble       = new MessageBubbleViewModel(mine, Group());

        Assert.AreEqual("Read by Bo, Cy", bubble.ReadBy);
        Assert.IsFalse(bubble.ShowsReadBy, "An older bubble shows the line only after a click.");
        bubble.ToggleTime();
        Assert.IsTrue(bubble.ShowsReadBy);
        bubble.SetStatus(isNewest: true, ChatCopy.Read, showsLock: false);
        Assert.IsTrue(bubble.ShowsReadBy);

        Assert.AreEqual(string.Empty, new MessageBubbleViewModel(mine, Conversation()).ReadBy);
        Assert.AreEqual(string.Empty, new MessageBubbleViewModel(mine with { ReadBy = ChatCopy.Read }, Group()).ReadBy, "A bare Read shows once, in the caption row.");
        Assert.AreEqual(string.Empty, new MessageBubbleViewModel(mine with { FromMe = false }, Group()).ReadBy);
    }

    /// <summary>
    /// The echo of a sent photo that carries only a small preview keeps the sent bytes, so the photo stays sharp and its
    /// menu works. The echo with the file then replaces it.
    /// </summary>
    [TestMethod]
    public void Update_PreviewEcho_KeepsSentBytes()
    {
        byte[] bytes   = new byte[100_000];
        var sentPart   = new MediaPart(string.Empty, [], string.Empty, [], bytes, "a.jpg", bytes.Length, 400, 300, MessageKind.Photo, "image/jpeg");
        ChatMessage m  = Message() with { Kind = MessageKind.Photo, Media = sentPart };
        var bubble     = new MessageBubbleViewModel(m);

        bubble.Update(m with { Media = sentPart with { InlineData = new byte[828], ActionMessageId = "a-1" } });
        Assert.AreSame(bytes, bubble.Media!.InlineData);
        Assert.AreEqual("a-1", bubble.Media.ActionMessageId);

        MediaPart file = sentPart with { MediaId = "m-1", InlineData = [] };
        bubble.Update(m with { Media = file });
        Assert.AreEqual("m-1", bubble.Media!.MediaId);
    }

    [TestMethod]
    public void IsGroupChat_FalseOneOnOneOrUnknown()
    {
        Assert.IsFalse(new MessageBubbleViewModel(Message(), Conversation()).IsGroupChat);
        Assert.IsFalse(new MessageBubbleViewModel(Message()).IsGroupChat);
    }

    [TestMethod]
    public void CanAct_FalseForTombstoneSendingFailedAndUnsent()
    {
        Assert.IsTrue(new MessageBubbleViewModel(Message()).CanAct);
        Assert.IsFalse(new MessageBubbleViewModel(Message() with { Kind = MessageKind.Tombstone }).CanAct);
        Assert.IsFalse(new MessageBubbleViewModel(Message() with { Status = MessageStatusType.OutgoingSending }).CanAct);
        Assert.IsFalse(new MessageBubbleViewModel(Message() with { Status = MessageStatusType.OutgoingFailedGeneric }).CanAct);
        Assert.IsFalse(new MessageBubbleViewModel(Message() with { Id = string.Empty, TmpId = "t1" }).CanAct);

        var bubble = new MessageBubbleViewModel(Message());
        bubble.MarkFailed();
        Assert.IsFalse(bubble.CanAct);
    }

    private static ChatMessage MediaMessage(MessageKind kind, string caption = "") =>
        Message(caption) with
        {
            Kind  = kind,
            Media = new MediaPart("media-1", [], string.Empty, [], [], "clip.mp4", 1234, 400, 300, kind, "video/mp4"),
        };

    [TestMethod]
    public void Bubble_Photo_NoCaption_ShowsNoText()
    {
        var bubble = new MessageBubbleViewModel(MediaMessage(MessageKind.Photo) with { Text = string.Empty });

        Assert.IsTrue(bubble.HasPhoto);
        Assert.IsFalse(bubble.HasFileCard);
        Assert.IsTrue(bubble.HasMediaFile);
        Assert.IsFalse(bubble.HasBodyText);
        Assert.AreEqual(ChatCopy.Photo, bubble.PhotoName);
        Assert.AreEqual(ChatCopy.Photo, bubble.ToString());
    }

    [TestMethod]
    public void Bubble_CaptionlessMedia_HasNoCopy()
    {
        var bare     = new MessageBubbleViewModel(MediaMessage(MessageKind.Photo) with { Text = string.Empty });
        var caption  = new MessageBubbleViewModel(MediaMessage(MessageKind.Photo, "At the beach"));
        var file     = new MessageBubbleViewModel(MediaMessage(MessageKind.File) with { Text = string.Empty });
        var text     = new MessageBubbleViewModel(Message("hi"));

        Assert.IsFalse(bare.HasCopyText);
        Assert.IsTrue(caption.HasCopyText);
        Assert.IsFalse(file.HasCopyText);
        Assert.IsTrue(text.HasCopyText);
    }

    [TestMethod]
    public void Bubble_ReceivedProgram_CannotOpen()
    {
        ChatMessage m = MediaMessage(MessageKind.File);
        var program   = new MessageBubbleViewModel(m with { Media = m.Media! with { Name = "setup.exe", Mime = "application/octet-stream" } });
        var document  = new MessageBubbleViewModel(m with { Media = m.Media! with { Name = "notes.pdf", Mime = "application/pdf" } });

        Assert.IsTrue(program.HasMediaFile);
        Assert.IsFalse(program.CanOpenMedia);
        Assert.IsTrue(document.CanOpenMedia);
    }

    [TestMethod]
    [DataRow(true, false, false, true)]
    [DataRow(true, true, false, false)]
    [DataRow(true, false, true, false)]
    [DataRow(false, false, false, false)]
    public void FocusRing_KeyboardOnly_NotInHighContrast(bool focused, bool byPointer, bool highContrast, bool expected) =>
        Assert.AreEqual(expected, MessageBubbleViewModel.ShowsFocusRing(focused, byPointer, highContrast));

    [TestMethod]
    public void Bubble_PhotoWithCaption_ShowsCaption()
    {
        var bubble = new MessageBubbleViewModel(MediaMessage(MessageKind.Photo, "At the beach"));

        Assert.AreEqual("At the beach", bubble.BodyText);
        Assert.AreEqual("At the beach", bubble.PhotoName);
    }

    [TestMethod]
    public void Bubble_File_IsCard_Video_FillsBubble()
    {
        var video = new MessageBubbleViewModel(MediaMessage(MessageKind.Video) with { Text = string.Empty });
        var file  = new MessageBubbleViewModel(MediaMessage(MessageKind.File) with { Text = string.Empty });

        Assert.IsTrue(video.HasVideo);
        Assert.IsTrue(video.FillsBubble);
        Assert.IsTrue(video.HasMediaFile);
        Assert.IsFalse(video.HasFileCard);
        Assert.IsFalse(video.HasPhoto);
        Assert.AreEqual(ChatCopy.Video, video.VideoName);
        Assert.IsFalse(video.HasBodyText);

        Assert.IsTrue(file.HasFileCard);
        Assert.IsFalse(file.HasVideo);
        Assert.IsFalse(file.FillsBubble);
        Assert.AreEqual("clip.mp4", file.FileName);
        Assert.AreEqual(1234, file.Media?.Size);
    }

    [TestMethod]
    [DataRow(MessageKind.Photo, "image/jpeg", "beach.jpg", ChatCopy.QuoteImage)]
    [DataRow(MessageKind.Photo, "image/gif", "party.gif", ChatCopy.QuoteGif)]
    [DataRow(MessageKind.Video, "video/mp4", "clip.mp4", ChatCopy.QuoteVideo)]
    [DataRow(MessageKind.File, "application/pdf", "notes.pdf", "notes.pdf")]
    [DataRow(MessageKind.File, "application/pdf", "", ChatCopy.File)]
    [DataRow(MessageKind.Audio, "audio/mp4", "Voice message.m4a", ChatCopy.VoiceMessage)]
    public void MediaLabel_NamesQuotedMedia(MessageKind kind, string mime, string name, string label)
    {
        var media  = new MediaPart("media-1", [], "thumb-1", [], [], name, 10, 40, 30, kind, mime);
        var bubble = new MessageBubbleViewModel(MediaMessage(kind) with { Text = string.Empty, Media = media });

        Assert.AreEqual(label, ChatFormat.MediaLabel(media));
        Assert.AreEqual(label, bubble.ReplyChipText);
    }

    [TestMethod]
    public void Bubble_VideoWithCaption_NamedByCaption()
    {
        var video = new MessageBubbleViewModel(MediaMessage(MessageKind.Video, "Goal!"));

        Assert.AreEqual("Goal!", video.VideoName);
        Assert.AreEqual("Goal!", video.BodyText);
    }

    [TestMethod]
    [DataRow(400, 300, 560, 400, 300)]
    [DataRow(1200, 900, 560, 480, 360)]
    [DataRow(2000, 500, 560, 560, 140)]
    [DataRow(1, 1, 560, 48, 48)]
    [DataRow(40, 20, 560, 48, 24)]
    [DataRow(64, 48, 560, 64, 48)]
    [DataRow(0, 0, 560, 240, 240)]
    [DataRow(0, 0, 200, 200, 200)]
    public void PhotoSize_FitsTheBubble(int width, int height, double maxWidth, double expectedWidth, double expectedHeight)
    {
        (double w, double h) = MessageBubbleViewModel.PhotoSize(width, height, maxWidth);

        Assert.AreEqual(expectedWidth, w);
        Assert.AreEqual(expectedHeight, h);
    }

    /// <summary>
    /// The full image decodes wide enough to fill its box once cropped, never wider than its own pixels.
    /// The cases are a landscape photo in the square box of unknown dimensions, a photo with swapped reported sides,
    /// a photo that matches its box, a small photo and an unknown size.
    /// The landscape case was blurry: the app decoded it only 240 wide, then stretched it 1.33 times to the box height.
    /// </summary>
    /// <param name="pixelWidth">The image's own width.</param>
    /// <param name="pixelHeight">The image's own height.</param>
    /// <param name="boxWidth">The box's width.</param>
    /// <param name="boxHeight">The box's height.</param>
    /// <param name="expected">The decode width.</param>
    [TestMethod]
    [DataRow(4000, 3000, 240, 240, 320)]
    [DataRow(4000, 3000, 270, 360, 480)]
    [DataRow(1200, 900, 480, 360, 480)]
    [DataRow(200, 100, 240, 240, 200)]
    [DataRow(0, 0, 240, 240, 240)]
    public void FillDecodeWidth_CoversTheBox_NeverUpscales(int pixelWidth, int pixelHeight, double boxWidth, double boxHeight, int expected) =>
        Assert.AreEqual(expected, MessageBubbleViewModel.FillDecodeWidth(pixelWidth, pixelHeight, boxWidth, boxHeight));
}

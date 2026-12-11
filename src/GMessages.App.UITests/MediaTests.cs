using System.IO.Compression;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.WindowsAPI;
using GMessages.App.UITests.Driver;
using GMessages.Presentation;
using GMessages.Presentation.Messaging;
using GMessages.Protocol.Proto;
using Keyboard = FlaUI.Core.Input.Keyboard;
using Mouse = FlaUI.Core.Input.Mouse;

namespace GMessages.App.UITests;

/// <summary>
/// Photos, videos and files in the chat. The photo bubble shows blurred, then sharp. The tests cover its reserved
/// size, its failure and retry, and its caption. They also cover the file card that opens in its app.
/// </summary>
[TestClass]
[TestCategory("UI")]
[DoNotParallelize]
public sealed partial class MediaTests : UiTest
{
    // The load states of the photo bubble. The test hooks report them in the item status.
    private const string Blurred = "Blurred";
    private const string Full    = "Full";
    private const string Failed  = "Failed";

    // A complete 1 x 1 GIF89a for a pasted GIF.
    private static readonly byte[] OnePixelGif = Convert.FromHexString("4749463839610100010080000000FFFFFF00000021F90400000000002C00000000010001000002024401003B");

    // A 1 x 1 GIF89a that moves. It has two frames, black and then white. Each frame lasts 100 ms, and the GIF loops.
    private static readonly byte[] TwoFrameGif = Convert.FromHexString(
        "47494638396101000100800000000000FFFFFF"
        + "21FF0B4E45545343415045322E30030100000"
        + "021F904040A0000002C000000000100010000020244010"
        + "021F904040A0000002C00000000010001000002024C0100"
        + "3B");

    /// <summary>
    /// The seeded photo in Mia's chat loads to the full image. The image on screen is blue.
    /// </summary>
    [TestMethod]
    public async Task ReceivedPhoto_ShowsImage()
    {
        await OpenMediaChatAsync();

        AutomationElement? photo = null;
        Wait.Until(() => (photo = FirstPhoto()) is not null, AppDriver.DefaultTimeout, () => "Mia's chat showed no photo.");
        WaitForStatus(photo!, Full);
        Assert.AreEqual(ChatCopy.Photo, AppDriver.SafeName(photo), "The photo without a caption isn't named Photo.");

        System.Drawing.Color center = CenterPixel(photo!);
        Assert.IsTrue(center.B > 180 && center.B > center.R + 100, $"The photo's middle reads {center}, not the photo's blue.");
    }

    /// <summary>
    /// A photo with no caption shows "Image" in its chat list row. The phone sends no snippet text for it.
    /// </summary>
    [TestMethod]
    public async Task ReceivedPhoto_RowSnippetSaysImage()
    {
        await OpenMediaChatAsync();

        Server.Phone.PushIncomingMedia("c-media", "image/png", Png(300, 200, SplitColors), "row.png");

        Wait.Until(() => App.TryFind("Row.c-media") is { } row && AppDriver.Search(row, e => AppDriver.SafeName(e) == ChatCopy.QuoteImage) is not null,
            AppDriver.DefaultTimeout, () => "Mia's row never named the photo Image.");
    }

    /// <summary>
    /// A thumbnail-only photo shows blurred and asks the phone for its full size. It turns sharp when the phone sends
    /// the full size and the message edit swaps its media. The bubble keeps the shape of the photo from its
    /// dimensions.
    /// </summary>
    [TestMethod]
    public async Task ReceivedPhoto_ThumbnailThenFull()
    {
        await OpenMediaChatAsync();
        Server.Phone.FullSizeDelay = TimeSpan.FromSeconds(2);

        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/png", Png(300, 200, SplitColors), "split.png", withThumbnail: true);
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Blurred);
        WaitForStatus(photo, Full);

        System.Drawing.Rectangle box = photo.BoundingRectangle;
        Assert.AreEqual(1.5, (double)box.Width / box.Height, 0.03, $"The photo's box {box} doesn't keep the photo's 3:2 shape.");
    }

    /// <summary>
    /// A photo that arrives while its download fails already has its full size in the chat. When a retry loads the
    /// photo, nothing moves and the chat stays on the newest message.
    /// </summary>
    [TestMethod]
    public async Task ReceivedPhoto_ReservesHeight_NoJump()
    {
        await OpenMediaChatAsync();
        Server.FailMediaDownloads = true;

        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/png", Png(400, 300, SplitColors), "tall.png");
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Failed);
        Thread.Sleep(500);
        System.Drawing.Rectangle before = photo.BoundingRectangle;
        Assert.AreEqual(4.0 / 3, (double)before.Width / before.Height, 0.03, $"The unloaded photo's box {before} isn't the photo's 4:3 shape.");

        Server.FailMediaDownloads = false;
        photo.Click();
        WaitForStatus(photo, Full);
        Thread.Sleep(500);
        System.Drawing.Rectangle after = photo.BoundingRectangle;
        Assert.AreEqual(before, after, "The photo moved or changed size when it loaded.");
        AssertAtNewest("Loading the photo");
    }

    /// <summary>
    /// A photo whose download fails shows a failure note over its placeholder. A click tries again and shows the
    /// photo.
    /// </summary>
    [TestMethod]
    public async Task ReceivedPhoto_DownloadFails_ShowsRetry()
    {
        await OpenMediaChatAsync();
        Server.FailMediaDownloads = true;

        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/png", Png(64, 64, SplitColors), "small.png");
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Failed);
        Wait.Until(() => HasText(photo, ChatCopy.PhotoLoadFailed), AppDriver.DefaultTimeout, () => $"'{ChatCopy.PhotoLoadFailed}' didn't show on the photo.");

        Server.FailMediaDownloads = false;
        photo.Click();
        WaitForStatus(photo, Full);
        Assert.IsFalse(HasText(photo, ChatCopy.PhotoLoadFailed), "The failure note stayed after the photo loaded.");
    }

    /// <summary>
    /// A photo sent with a caption shows both in one bubble. The caption names the photo and sits under it.
    /// </summary>
    [TestMethod]
    public async Task PhotoWithCaption_ShowsBoth()
    {
        await OpenMediaChatAsync();

        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/png", Png(200, 200, SplitColors), "beach.png", caption: "At the beach");
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        AutomationElement text  = App.Find("Bubble." + message.MessageID);
        WaitForStatus(photo, Full);

        Assert.AreEqual("At the beach", AppDriver.SafeName(text), "The caption isn't the bubble's text.");
        Assert.AreEqual("At the beach", AppDriver.SafeName(photo), "The photo isn't named by its caption.");
        Assert.IsTrue(text.BoundingRectangle.Top >= photo.BoundingRectangle.Bottom, $"The caption ({text.BoundingRectangle}) isn't under the photo ({photo.BoundingRectangle}).");
    }

    /// <summary>
    /// A received file shows as a card with its name and size. A click saves the file to the Downloads folder and opens
    /// nothing. The confirmation shows, and its Open opens the saved file. The test hook notes the path instead.
    /// </summary>
    [TestMethod]
    public async Task ReceivedFile_Card_SavesToDownloads()
    {
        await OpenMediaChatAsync();
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 notes for the trip");

        Message message        = Server.Phone.PushIncomingMedia("c-media", "application/pdf", bytes, "notes.pdf");
        AutomationElement card = App.Find("Bubble.File." + message.MessageID);
        Assert.AreEqual("notes.pdf", AppDriver.SafeName(card), "The card isn't named by the file name.");
        Wait.Until(() => HasText(card, "27 bytes"), AppDriver.DefaultTimeout, () => "The card doesn't show the file's size.");

        card.Click();
        string path = Path.Combine(App.DataDir, "Downloads", "notes.pdf");
        Wait.Until(() => File.Exists(path) && new FileInfo(path).Length == bytes.Length, AppDriver.DefaultTimeout, () => "Clicking the card didn't save the file to Downloads.");
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path), "The saved file doesn't hold the bytes sent.");
        Wait.Until(() => card.Properties.ItemStatus.ValueOrDefault == "Ready" && HasText(card, "27 bytes"), AppDriver.DefaultTimeout,
            () => $"The card stayed '{card.Properties.ItemStatus.ValueOrDefault}' after the download.");

        string launched = Path.Combine(App.DataDir, "launched.txt");
        Assert.IsFalse(File.Exists(launched), "Clicking the card opened the file.");
        AutomationElement bar = App.Find("Main.Downloaded");
        Assert.IsTrue(HasText(bar, ChatCopy.SavedToDownloads), $"The confirmation doesn't read '{ChatCopy.SavedToDownloads}'.");
        App.Find("Main.Downloaded.Open").Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => File.Exists(launched), AppDriver.DefaultTimeout, () => "Open in the confirmation opened nothing.");
        Assert.AreEqual(path, File.ReadAllLines(launched)[^1], true, "Open in the confirmation opened another file.");
    }

    /// <summary>
    /// Save as in the photo menu writes the photo bytes to the picked file. It marks the file as downloaded from the
    /// internet. The test hook picks the path, but the app still creates and sets up the dialog.
    /// </summary>
    [TestMethod]
    public async Task SaveAs_WritesPickedFile()
    {
        await OpenMediaChatAsync();
        byte[] bytes            = Png(64, 64, SplitColors);
        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/png", bytes, "keep.png");
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Full);

        string target = Path.Combine(App.DataDir, "saved-" + Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllText(Path.Combine(App.DataDir, "save-pick.txt"), target);
        OpenMenu(photo);
        App.Find("Bubble.SaveAs").Patterns.Invoke.Pattern.Invoke();

        Wait.Until(() => File.Exists(target) && new FileInfo(target).Length == bytes.Length, AppDriver.DefaultTimeout, () => "Save as wrote nothing to the picked file.");
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(target), "The saved file doesn't hold the photo.");
        Assert.IsTrue(File.Exists(target + ":Zone.Identifier"), "The saved file has no mark of the web.");
    }

    /// <summary>
    /// Copy image in the photo menu puts the photo on the clipboard as a picture. A paste into the message box makes
    /// a photo chip.
    /// </summary>
    [TestMethod]
    public async Task CopyImage_PastesAsPhoto()
    {
        await OpenMediaChatAsync();
        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/png", Png(64, 64, SplitColors), "copy.png");
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Full);

        CopyImageAndPaste(photo, message.MessageID);
    }

    /// <summary>
    /// Copy image on a GIF keeps the animation. The paste sends the GIF byte for byte, not the first frame as a PNG.
    /// </summary>
    [TestMethod]
    public async Task CopyImage_Gif_PastesAsTheGif()
    {
        await OpenMediaChatAsync();
        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/gif", TwoFrameGif, "party.gif");
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Full);

        CopyImageAndPaste(photo, message.MessageID);
        App.Find("Chat.Send").Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => Server.Phone.Sent.Count == 1, AppDriver.DefaultTimeout, () => $"The phone got {Server.Phone.Sent.Count} sends, not the GIF.");
        MediaContent media = Server.Phone.Sent[0].MessagePayload.MessageInfo.Single().MediaContent;
        Assert.AreEqual("image/gif", media.MimeType, "The copied GIF went as another type.");
        Assert.AreEqual(TwoFrameGif.LongLength, media.Size, "The copied GIF wasn't sent byte for byte.");
    }

    // Runs Copy image in the menu of the photo, then pastes into the message box. The copy ends after the click, so the
    // paste waits for the note of the test hook.
    private void CopyImageAndPaste(AutomationElement photo, string messageId)
    {
        OpenMenu(photo);
        AutomationElement copy = App.Find("Bubble.CopyImage");
        Assert.AreEqual(ChatCopy.CopyImage, AppDriver.SafeName(copy));
        copy.Patterns.Invoke.Pattern.Invoke();

        string copied = Path.Combine(App.DataDir, "copy-image.txt");
        Wait.Until(() => File.Exists(copied) && File.ReadAllText(copied) == messageId, AppDriver.DefaultTimeout, () => "Copy image never finished.");
        App.Find("Chat.Draft").Focus();
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_V);
        App.Find("Chat.Attachment.1");
    }

    /// <summary>
    /// Phones often name a photo without an extension. Save as offers that name with the extension of the mime type,
    /// not a <c>.bin</c> extension.
    /// </summary>
    [TestMethod]
    public async Task SaveAs_NameWithoutExtension_OffersMimeExtension()
    {
        await OpenMediaChatAsync();
        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/png", Png(64, 64, SplitColors), "IMG_0042");
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Full);

        string target = Path.Combine(App.DataDir, "saved-" + Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllText(Path.Combine(App.DataDir, "save-pick.txt"), target);
        OpenMenu(photo);
        App.Find("Bubble.SaveAs").Patterns.Invoke.Pattern.Invoke();

        string offered = Path.Combine(App.DataDir, "save-as.txt");
        Wait.Until(() => File.Exists(offered), AppDriver.DefaultTimeout, () => "Save as never set up its dialog.");
        Assert.AreEqual("IMG_0042.png", File.ReadAllText(offered), "Save as didn't offer the photo's own type.");
    }

    /// <summary>
    /// Download in the menu saves a photo and a file to the Downloads folder of the test hook. The saved files hold
    /// the bytes and the mark of the web. A second copy gets the name "name (1)". The "Saved to Downloads" note shows.
    /// Its Show in folder button opens the folder, and the test hook notes the folder.
    /// </summary>
    [TestMethod]
    public async Task Download_FromMenu_SavesToDownloads()
    {
        await OpenMediaChatAsync();
        string downloads        = Path.Combine(App.DataDir, "Downloads");
        byte[] bytes            = Png(64, 64, SplitColors);
        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/png", bytes, "keep.png");
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Full);

        foreach (string name in (string[])["keep.png", "keep (1).png"])
        {
            OpenMenu(photo);
            App.Find("Bubble.Download").Patterns.Invoke.Pattern.Invoke();
            string path = Path.Combine(downloads, name);
            Wait.Until(() => File.Exists(path) && new FileInfo(path).Length == bytes.Length, AppDriver.DefaultTimeout, () => $"Download didn't save '{name}'.");
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path), $"'{name}' doesn't hold the photo.");
            Assert.IsTrue(File.Exists(path + ":Zone.Identifier"), $"'{name}' has no mark of the web.");
        }

        AutomationElement bar = App.Find("Main.Downloaded");
        Assert.IsTrue(HasText(bar, ChatCopy.SavedToDownloads), $"The confirmation doesn't read '{ChatCopy.SavedToDownloads}'.");
        App.Find("Main.Downloaded.ShowInFolder").Patterns.Invoke.Pattern.Invoke();
        string launched = Path.Combine(App.DataDir, "launched.txt");
        Wait.Until(() => File.Exists(launched), AppDriver.DefaultTimeout, () => "Show in folder opened nothing.");
        Assert.AreEqual(downloads, File.ReadAllLines(launched)[^1], true, "Show in folder opened another folder.");

        byte[] pdf             = System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 notes for the trip");
        Message file           = Server.Phone.PushIncomingMedia("c-media", "application/pdf", pdf, "notes.pdf");
        AutomationElement card = App.Find("Bubble.File." + file.MessageID);
        OpenMenu(card);
        App.Find("Bubble.Download").Patterns.Invoke.Pattern.Invoke();
        string pdfPath = Path.Combine(downloads, "notes.pdf");
        Wait.Until(() => File.Exists(pdfPath) && new FileInfo(pdfPath).Length == pdf.Length, AppDriver.DefaultTimeout, () => "Download didn't save the file.");
    }

    /// <summary>
    /// Open with in the photo menu launches the temp copy of the photo with the Windows app picker. The test hook
    /// notes the path and the word <c>picker</c> instead.
    /// </summary>
    [TestMethod]
    public async Task OpenWith_Photo_LaunchesPickerWithFile()
    {
        await OpenMediaChatAsync();
        byte[] bytes            = Png(64, 64, SplitColors);
        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/png", bytes, "pick.png");
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Full);

        OpenMenu(photo);
        AutomationElement openWith = App.Find("Bubble.OpenWith");
        Assert.AreEqual(ChatCopy.OpenWith, AppDriver.SafeName(openWith));
        openWith.Patterns.Invoke.Pattern.Invoke();

        string path = LaunchedWithPicker("Open with");
        Assert.AreEqual("pick.png", Path.GetFileName(path), "Open with launched another file.");
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path), "Open with's file doesn't hold the photo.");
    }

    /// <summary>
    /// A received program has no Open in its menu, because the app never opens a program. The menu still offers
    /// Open with, because the Windows picker and launcher refuse to run a program themselves.
    /// </summary>
    [TestMethod]
    public async Task OpenWith_ReceivedProgram_StillOffered()
    {
        await OpenMediaChatAsync();
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes("MZ not really a program");

        Message message        = Server.Phone.PushIncomingMedia("c-media", "application/octet-stream", bytes, "setup.exe");
        AutomationElement card = App.Find("Bubble.File." + message.MessageID);
        OpenMenu(card);

        App.Find("Bubble.OpenWith");
        Assert.IsNull(App.TryFind("Bubble.Open"), "A received program's menu offers Open.");
        Keyboard.Type(VirtualKeyShort.ESCAPE);
    }

    /// <summary>
    /// A photo whose name is not an openable type still offers Open. Open shows the photo in the viewer of the app and
    /// launches nothing.
    /// </summary>
    [TestMethod]
    public async Task Open_PhotoOutsideAllowlist_OpensViewer()
    {
        await OpenMediaChatAsync();
        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/png", Png(64, 64, SplitColors), "snap.img");
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Full);

        OpenMenu(photo);
        App.Find("Bubble.Open").Patterns.Invoke.Pattern.Invoke();

        App.Find("PhotoViewer.Photo");
        Assert.IsFalse(File.Exists(Path.Combine(App.DataDir, "launched.txt")), "Open launched the photo outside the app.");
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        WaitForGone("PhotoViewer.Photo");
    }

    /// <summary>
    /// A picked photo shows as a chip. Send uploads the photo. The phone gets a media message and then the text as a
    /// separate message. The chat of Mia is RCS, and RCS refuses captions. The bubble shows the photo in its
    /// shape, and the chip is gone.
    /// </summary>
    [TestMethod]
    public async Task Attach_Photo_SendsAndShows()
    {
        await OpenMediaChatAsync();
        byte[] bytes = Png(300, 200, SplitColors);
        Pick(("split.png", bytes));

        App.Find("Chat.Attach").Patterns.Invoke.Pattern.Invoke();
        AutomationElement chip = App.Find("Chat.Attachment.1");
        Assert.AreEqual("split.png", AppDriver.SafeName(chip), "The chip isn't named by the file name.");

        App.Find("Chat.Draft").Patterns.Value.Pattern.SetValue("Look");
        App.Find("Chat.Send").Patterns.Invoke.Pattern.Invoke();

        Wait.Until(() => Server.Phone.Sent.Count == 2, AppDriver.DefaultTimeout, () => $"The phone got {Server.Phone.Sent.Count} sends, not the photo and the text.");
        MessageInfo media = Server.Phone.Sent[0].MessagePayload.MessageInfo.Single();
        Assert.AreEqual("split.png", media.MediaContent.MediaName, "The phone got another attachment.");
        Assert.AreEqual("image/png", media.MediaContent.MimeType, "The photo went with another type.");
        Assert.AreEqual("Look", FakeGoogle.FakePhone.SentText(Server.Phone.Sent[1]), "The text didn't follow the photo.");
        Wait.Until(() => App.TryFind("Chat.Attachment.1") is null, AppDriver.DefaultTimeout, () => "The chip stayed after Send.");

        // The echo of the photo comes before the echo of the text.
        string echoId           = Server.Phone.Chats.Page("c-media", 2, null).Page[1].MessageID;
        AutomationElement photo = App.Find("Bubble.Photo." + echoId);
        WaitForStatus(photo, Full);
        System.Drawing.Rectangle box = photo.BoundingRectangle;
        Assert.AreEqual(1.5, (double)box.Width / box.Height, 0.03, $"The sent photo's box {box} doesn't keep its 3:2 shape.");
    }

    /// <summary>
    /// The echo of a sent photo brings a media ID. The photo stays on screen and never clears, and nothing downloads
    /// it again, because the bytes sent are the photo.
    /// </summary>
    [TestMethod]
    public async Task SentPhoto_Echo_NoReload()
    {
        await OpenMediaChatAsync();
        AutomationElement? first = null;
        Wait.Until(() => (first = FirstPhoto()) is not null, AppDriver.DefaultTimeout, () => "Mia's chat showed no photo.");
        string seeded = first!.Properties.AutomationId.ValueOrDefault ?? string.Empty;
        Pick(("split.png", Png(300, 200, SplitColors)));
        App.Find("Chat.Attach").Patterns.Invoke.Pattern.Invoke();
        App.Find("Chat.Attachment.1");
        App.Find("Chat.Send").Patterns.Invoke.Pattern.Invoke();

        AutomationElement? photo = null;
        Wait.Until(() => (photo = SentPhoto(seeded)) is not null, AppDriver.DefaultTimeout, () => "The sent photo didn't show.");
        WaitForStatus(photo!, Full);
        Wait.Until(() => Server.Phone.Sent.Count == 1, AppDriver.DefaultTimeout, () => "The phone didn't get the photo.");
        string mediaId  = Server.Phone.Sent[0].MessagePayload.MessageInfo.Single().MediaContent.MediaID;
        string echoId   = Server.Phone.Chats.Page("c-media", 1, null).Page[0].MessageID;

        bool echoed    = false;
        DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (DateTime.UtcNow < until)
        {
            Assert.AreEqual(Full, photo!.Properties.ItemStatus.ValueOrDefault, "The sent photo cleared when its echo arrived.");
            echoed |= photo.Properties.AutomationId.ValueOrDefault == "Bubble.Photo." + echoId;
            Thread.Sleep(30);
        }

        Assert.IsTrue(echoed, "The sent photo's echo never arrived.");
        CollectionAssert.DoesNotContain(Server.DownloadedMediaIds.ToList(), mediaId, "The sent photo downloaded again after its echo.");
    }

    /// <summary>
    /// A photo sent from here shows the upload spinner over the bottom right of the photo during the upload. The
    /// photo keeps its own height, with nothing under it. The spinner goes when the phone has the photo.
    /// </summary>
    [TestMethod]
    public async Task SendPhoto_ShowsUploadSpinnerUntilSent()
    {
        await OpenMediaChatAsync();
        AutomationElement? first = null;
        Wait.Until(() => (first = FirstPhoto()) is not null, AppDriver.DefaultTimeout, () => "Mia's chat showed no photo.");
        string seeded      = first!.Properties.AutomationId.ValueOrDefault ?? string.Empty;
        Server.UploadDelay = TimeSpan.FromSeconds(3);
        Pick(("split.png", Png(300, 200, SplitColors)));
        App.Find("Chat.Attach").Patterns.Invoke.Pattern.Invoke();
        App.Find("Chat.Attachment.1");
        App.Find("Chat.Send").Patterns.Invoke.Pattern.Invoke();

        AutomationElement? spinner = null;
        AutomationElement? photo   = null;
        Wait.Until(() => (spinner = UploadSpinner()) is not null, AppDriver.DefaultTimeout, () => "The upload spinner didn't show while the photo uploaded.");
        Wait.Until(() => (photo = SentPhoto(seeded)) is not null, AppDriver.DefaultTimeout, () => "The sent photo didn't show.");
        System.Drawing.Rectangle ring = spinner!.BoundingRectangle;
        System.Drawing.Rectangle box  = photo!.BoundingRectangle;
        Assert.IsTrue(box.Contains(ring), $"The spinner {ring} isn't over the photo {box}.");
        Assert.IsTrue(ring.Left > box.Left + (box.Width / 2) && ring.Top > box.Top + (box.Height / 2), $"The spinner {ring} isn't at the bottom right of the photo {box}.");
        Assert.AreEqual(1.5, (double)box.Width / box.Height, 0.03, $"The sending photo's box {box} doesn't keep its 3:2 shape.");
        Assert.AreEqual(ChatCopy.Sending, AppDriver.SafeName(spinner), "The spinner isn't named for a screen reader.");

        Wait.Until(() => Server.Phone.Sent.Count == 1, AppDriver.DefaultTimeout, () => "The phone didn't get the photo.");
        Wait.Until(() => UploadSpinner() is null, AppDriver.DefaultTimeout, () => "The upload spinner stayed after the photo was sent.");
    }

    /// <summary>
    /// A file that is not a photo shows the upload spinner too while it sends from here. The spinner sits at the right
    /// end of the file card, after the name.
    /// </summary>
    [TestMethod]
    public async Task SendFile_ShowsUploadSpinnerUntilSent()
    {
        await OpenMediaChatAsync();
        Server.UploadDelay = TimeSpan.FromSeconds(3);
        Pick(("notes.pdf", "%PDF-1.4 test"u8.ToArray()));
        App.Find("Chat.Attach").Patterns.Invoke.Pattern.Invoke();
        App.Find("Chat.Attachment.1");
        App.Find("Chat.Send").Patterns.Invoke.Pattern.Invoke();

        AutomationElement? spinner = null;
        Wait.Until(() => (spinner = UploadSpinner()) is not null, AppDriver.DefaultTimeout, () => "The upload spinner didn't show while the file uploaded.");
        AutomationElement card = AppDriver.Search(App.Find("Chat.Messages"), e => e.Properties.AutomationId.ValueOrDefault?.StartsWith("Bubble.File.", StringComparison.Ordinal) == true)
            ?? throw new AssertFailedException("The sending file showed no file card.");
        System.Drawing.Rectangle ring = spinner!.BoundingRectangle;
        System.Drawing.Rectangle box  = card.BoundingRectangle;
        Assert.IsTrue(box.Contains(ring) && ring.Left > box.Left + (box.Width / 2), $"The spinner {ring} isn't at the right end of the file card {box}.");
        Wait.Until(() => Server.Phone.Sent.Count == 1, AppDriver.DefaultTimeout, () => "The phone didn't get the file.");
        Wait.Until(() => UploadSpinner() is null, AppDriver.DefaultTimeout, () => "The upload spinner stayed after the file was sent.");
    }

    private AutomationElement? UploadSpinner() =>
        App.TryFind("Chat.Messages") is { } list
            ? AppDriver.Search(list, e => e.Properties.AutomationId.ValueOrDefault?.StartsWith("Upload.", StringComparison.Ordinal) == true)
            : null;

    /// <summary>
    /// A download that stalls gives up after the download timeout, which the test hook shortens. The photo shows its
    /// failure, and a click tries again and shows the photo.
    /// </summary>
    [TestMethod]
    public async Task StalledDownload_ShowsFailed()
    {
        await OpenMediaChatAsync();
        File.WriteAllText(Path.Combine(App.DataDir, "download-timeout.txt"), "2");
        Server.MediaDownloadDelay = TimeSpan.FromSeconds(60);

        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/png", Png(64, 64, SplitColors), "stalled.png");
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Failed);
        Assert.IsTrue(HasText(photo, ChatCopy.PhotoLoadFailed), $"'{ChatCopy.PhotoLoadFailed}' didn't show on the stalled photo.");

        Server.MediaDownloadDelay = TimeSpan.Zero;
        photo.Click();
        WaitForStatus(photo, Full);
    }

    /// <summary>
    /// A thumbnail-only photo whose full size never comes from the phone offers a retry when the wait runs out.
    /// The test hook shortens that wait.
    /// </summary>
    [TestMethod]
    public async Task ReceivedPhoto_FullSizeNeverArrives_ShowsRetry()
    {
        await OpenMediaChatAsync();
        File.WriteAllText(Path.Combine(App.DataDir, "full-size-wait.txt"), "2");
        Server.Phone.FullSizeDelay = Timeout.InfiniteTimeSpan;

        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/png", Png(300, 200, SplitColors), "never.png", withThumbnail: true);
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Blurred);
        WaitForStatus(photo, Failed);
        Assert.IsTrue(HasText(photo, ChatCopy.PhotoLoadFailed), $"'{ChatCopy.PhotoLoadFailed}' didn't show when the full size never came.");
    }

    /// <summary>
    /// The paperclip sits inside the right edge of the message box, left of the mic.
    /// </summary>
    [TestMethod]
    public async Task Attach_InsideDraftBox_LeftOfMic()
    {
        await OpenMediaChatAsync();

        System.Drawing.Rectangle box    = App.Find("Chat.Draft").BoundingRectangle;
        System.Drawing.Rectangle attach = App.Find("Chat.Attach").BoundingRectangle;
        System.Drawing.Rectangle record = App.Find("Chat.Record").BoundingRectangle;
        Assert.IsTrue(box.Contains(attach), $"The paperclip {attach} isn't inside the message box {box}.");
        Assert.IsTrue(attach.Right <= record.Left, $"The paperclip {attach} isn't left of the mic {record}.");
        Assert.IsTrue(attach.Left > box.Left + (box.Width / 2), $"The paperclip {attach} isn't on the message box's right side {box}.");
    }

    /// <summary>
    /// A file dragged from File Explorer onto the message box becomes an attachment chip.
    /// </summary>
    [TestMethod]
    public async Task Drop_FromExplorer_AddsChip()
    {
        await OpenMediaChatAsync();

        // The folder is in the data folder of the run, which the driver deletes after the test.
        string folder = Path.Combine(App.DataDir, "gm-drop-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "dropme.png"), Png(40, 40, SplitColors));

        // Only a window that was not open before is the test's window. Thus the test never moves or closes a window of the user.
        // "/separate" opens a new window, not a tab in a window of the user.
        AutomationElement desktop = App.Automation.GetDesktop();
        var before                = desktop.FindAllChildren().Select(w => w.Properties.NativeWindowHandle.ValueOrDefault).ToHashSet();
        System.Diagnostics.Process.Start("explorer.exe", $"/separate,\"{folder}\"")?.Dispose();
        string title  = Path.GetFileName(folder);
        Window? found = null;
        Wait.Until(() => (found = desktop.FindAllChildren().FirstOrDefault(w => !before.Contains(w.Properties.NativeWindowHandle.ValueOrDefault)
                && w.Properties.Name.ValueOrDefault?.Contains(title, StringComparison.Ordinal) == true)?.AsWindow()) is not null,
            AppDriver.DefaultTimeout, () => "Explorer didn't open the folder in a new window.");
        Window explorer = found!;

        try
        {
            AutomationElement? item = null;
            Wait.Until(() => (item = explorer.FindFirstDescendant(c => c.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem))) is not null,
                AppDriver.DefaultTimeout, () => "Explorer didn't show the file.");

            AutomationElement draft      = App.Find("Chat.Draft");
            System.Drawing.Rectangle box = draft.BoundingRectangle;
            var dropPoint                = new System.Drawing.Point(box.Left + 40, box.Top + (box.Height / 2));
            int appProcess               = draft.Properties.ProcessId.Value;

            // Explorer must not cover the message box, or the drop lands in Explorer. A maximized window does not move.
            // Explorer goes above the message box. When there is no room above, it goes to the left of the drop point.
            const int ExplorerWidth  = 600;
            const int ExplorerHeight = 360;
            explorer.Patterns.Window.Pattern.SetWindowVisualState(FlaUI.Core.Definitions.WindowVisualState.Normal);
            explorer.Patterns.Transform.Pattern.Resize(ExplorerWidth, ExplorerHeight);
            bool roomAbove = box.Top - ExplorerHeight - 20 >= 0;
            explorer.Patterns.Transform.Pattern.Move(roomAbove ? box.Left : Math.Max(0, dropPoint.X - ExplorerWidth - 20), roomAbove ? box.Top - ExplorerHeight - 20 : 0);
            Wait.Until(() => App.Automation.FromPoint(dropPoint).Properties.ProcessId.ValueOrDefault == appProcess, AppDriver.DefaultTimeout,
                () => $"Explorer still covers the message box at {dropPoint}.");

            System.Drawing.Rectangle from = item!.BoundingRectangle;
            Mouse.MoveTo(new System.Drawing.Point(from.Left + 20, from.Top + (from.Height / 2)));
            Mouse.Down(FlaUI.Core.Input.MouseButton.Left);
            PointerInput.DragTo(dropPoint);

            // OLE sends DragOver only while the pointer rests on the target. The release must come after it.
            Thread.Sleep(400);
            Mouse.Up(FlaUI.Core.Input.MouseButton.Left);

            App.Find("Chat.Attachment.1");
            Assert.IsTrue(App.Find("Chat.Send").IsEnabled, "Send is off with a dropped file waiting.");
        }
        finally
        {
            explorer.Close();
        }
    }

    /// <summary>
    /// Two picked files show as two chips. The remove button of a chip drops only that chip. With no chip left,
    /// Send turns off.
    /// </summary>
    [TestMethod]
    public async Task Attach_RemoveChip()
    {
        await OpenMediaChatAsync();
        Pick(("blue.png", Png(20, 20, (_, _, _) => (40, 60, 220))), ("notes.pdf", System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 notes")));

        App.Find("Chat.Attach").Patterns.Invoke.Pattern.Invoke();
        App.Find("Chat.Attachment.1");
        Assert.AreEqual("notes.pdf", AppDriver.SafeName(App.Find("Chat.Attachment.2")), "The file chip isn't named by the file name.");
        Assert.AreEqual(ChatCopy.RemoveAttachment, AppDriver.SafeName(App.Find("Chat.RemoveAttachment.1")), "The remove button has another name.");
        Assert.IsTrue(App.Find("Chat.Send").IsEnabled, "Send is off with attachments waiting.");

        App.Find("Chat.RemoveAttachment.1").Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => App.TryFind("Chat.Attachment.1") is null, AppDriver.DefaultTimeout, () => "The removed chip stayed.");
        Assert.IsNotNull(App.TryFind("Chat.Attachment.2"), "Removing one chip took the other too.");

        App.Find("Chat.RemoveAttachment.2").Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => !App.Find("Chat.Send").IsEnabled, AppDriver.DefaultTimeout, () => "Send stayed on with nothing to send.");
        Assert.IsEmpty(Server.Phone.Sent, "Removing chips sent something.");
    }

    /// <summary>
    /// The remove × of a chip keeps its round fill while hovered. The clear hover of the icon style does not wipe it.
    /// </summary>
    [TestMethod]
    public async Task Attach_RemoveButton_KeepsItsFillOnHover()
    {
        await OpenMediaChatAsync();
        Pick(("notes.pdf", System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 notes")));
        App.Find("Chat.Attach").Patterns.Invoke.Pattern.Invoke();
        System.Drawing.Rectangle remove = App.Find("Chat.RemoveAttachment.1").BoundingRectangle;

        // The sample point is inside the circle and clear of the ×, so it reads the fill.
        var at = new System.Drawing.Point(remove.Left + (remove.Width / 2), remove.Top + 4);
        Thread.Sleep(300);
        System.Drawing.Color resting = PixelAt(at.X, at.Y);
        PointerInput.Hover(remove);
        Thread.Sleep(400);
        System.Drawing.Color hovered = PixelAt(at.X, at.Y);

        int change = Math.Abs(resting.R - hovered.R) + Math.Abs(resting.G - hovered.G) + Math.Abs(resting.B - hovered.B);
        Assert.IsTrue(change < 30, $"The × circle's fill went from {resting} to {hovered} on hover.");
    }

    /// <summary>
    /// The attachment chips sit directly on the message box, like the reply chip. The owner asked: "any attachment
    /// should do that". With a reply as well, they stack: the reply on top, then the chips, then the box.
    /// </summary>
    [TestMethod]
    public async Task Attach_ChipsJoinDraftBox_UnderReply()
    {
        await OpenMediaChatAsync();
        Pick(("blue.png", Png(20, 20, (_, _, _) => (40, 60, 220))));

        App.Find("Chat.Attach").Patterns.Invoke.Pattern.Invoke();
        App.Find("Chat.Attachment.1");
        AssertJoinedToDraft("Chat.AttachStrip");

        Message message = Server.Phone.PushIncoming("c-media", "joined up");
        App.Find("Bubble." + message.MessageID).RightClick();
        App.Find("Bubble.Reply").Patterns.Invoke.Pattern.Invoke();
        App.WaitForText("Chat.ReplyingTo", "joined up");
        AssertJoinedToDraft("Chat.AttachStrip");
        System.Drawing.Rectangle cancel = App.Find("Chat.CancelReply").BoundingRectangle;
        System.Drawing.Rectangle strip  = App.Find("Chat.AttachStrip").BoundingRectangle;
        Assert.IsLessThanOrEqualTo(strip.Top, cancel.Bottom, $"The reply chip ({cancel}) isn't above the chips ({strip}).");
    }

    /// <summary>
    /// A GIF pasted into the message box as a copied file becomes one chip. The emoji panel GIFs and Explorer hand
    /// over GIFs this way. The chip sends as <c>image/gif</c> with its own bytes, so the GIF still moves on the phone.
    /// </summary>
    [TestMethod]
    public async Task Paste_Gif_OneChip_SendsAsGif()
    {
        await OpenMediaChatAsync();

        PasteIntoDraft("file " + WriteFile("party.gif", OnePixelGif));
        App.Find("Chat.Attachment.1");
        Assert.IsNull(App.TryFind("Chat.Attachment.2"), "One GIF made more than one chip.");

        App.Find("Chat.Send").Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => Server.Phone.Sent.Count == 1, AppDriver.DefaultTimeout, () => $"The phone got {Server.Phone.Sent.Count} sends, not the GIF.");
        MediaContent media = Server.Phone.Sent[0].MessagePayload.MessageInfo.Single().MediaContent;
        Assert.AreEqual("image/gif", media.MimeType, "The GIF went with another type.");
        Assert.AreEqual(OnePixelGif.LongLength, media.Size, "The GIF wasn't sent byte for byte.");
    }

    /// <summary>
    /// The GIF tab of the Windows emoji panel hands over HTML and a bitmap of the first frame. It hands over no GIF
    /// or file format. The HTML has an <c>img</c> of the GIF on Tenor. The owner log showed this. The paste becomes
    /// the linked GIF, which the app fetches. It sends as <c>image/gif</c> byte for byte, not as a still PNG.
    /// </summary>
    [TestMethod]
    public async Task Paste_EmojiPanelGif_SendsTheLinkedGif()
    {
        await OpenMediaChatAsync();
        Server.WebGif = TwoFrameGif;

        string url = new Uri(Server.BaseUrl, "web-gif.gif").AbsoluteUri;
        PasteIntoDraft($"html <img src=\"{url}\" alt=\"GIF\">", "bitmap " + WriteFile("frame.png", Png(8, 8, (_, _, _) => (200, 40, 40))));
        App.Find("Chat.Attachment.1");
        Assert.IsNull(App.TryFind("Chat.Attachment.2"), "One GIF made more than one chip.");

        App.Find("Chat.Send").Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => Server.Phone.Sent.Count == 1, AppDriver.DefaultTimeout, () => $"The phone got {Server.Phone.Sent.Count} sends, not the GIF.");
        MediaContent media = Server.Phone.Sent[0].MessagePayload.MessageInfo.Single().MediaContent;
        Assert.AreEqual("image/gif", media.MimeType, "The emoji panel's GIF went as another type.");
        Assert.AreEqual(TwoFrameGif.LongLength, media.Size, "The emoji panel's GIF wasn't sent byte for byte.");
    }

    /// <summary>
    /// A GIF in a bubble moves. Its full image is an Image, because an ImageBrush shows only the first frame, and the
    /// decoded picture is animated. A GIF with no caption keeps its own shape and does not fill the width of the row.
    /// </summary>
    [TestMethod]
    public async Task GifBubble_Animates()
    {
        await OpenMediaChatAsync();
        Message message         = Server.Phone.PushIncomingMedia("c-media", "image/gif", TwoFrameGif, "party.gif");
        AutomationElement photo = App.Find("Bubble.Photo." + message.MessageID);
        WaitForStatus(photo, Full);
        Thread.Sleep(500);
        System.Drawing.Rectangle box = photo.BoundingRectangle;
        Assert.AreEqual(1.0, (double)box.Width / box.Height, 0.03, $"The square GIF's box {box} isn't square.");

        string animated = Path.Combine(App.DataDir, "animated-photo.txt");
        Wait.Until(() => File.Exists(animated), AppDriver.DefaultTimeout, () => "The GIF's bubble shows a still picture.");
        Assert.AreEqual(message.MessageID, File.ReadAllText(animated));
    }

    /// <summary>
    /// A moving GIF sent from here fills its whole box after the upload and its echo. The owner saw a band of the
    /// blurred thumbnail under a sent GIF.
    /// </summary>
    [TestMethod]
    public async Task SentGif_FillsItsBox()
    {
        await OpenMediaChatAsync();
        AutomationElement? first = null;
        Wait.Until(() => (first = FirstPhoto()) is not null, AppDriver.DefaultTimeout, () => "Mia's chat showed no photo.");
        string seeded        = first!.Properties.AutomationId.ValueOrDefault ?? string.Empty;
        Server.UploadDelay   = TimeSpan.FromSeconds(2);
        Pick(("party.gif", StripedGif()));
        App.Find("Chat.Attach").Patterns.Invoke.Pattern.Invoke();
        App.Find("Chat.Attachment.1");
        App.Find("Chat.Send").Patterns.Invoke.Pattern.Invoke();

        // A text follows the GIF at once, so the GIF is no longer the last of its group.
        Wait.Until(() => SentPhoto(seeded) is not null, AppDriver.DefaultTimeout, () => "The sent GIF didn't show.");
        App.Find("Chat.Draft").Patterns.Value.Pattern.SetValue("this but my entire body");
        App.Find("Chat.Send").Patterns.Invoke.Pattern.Invoke();

        Wait.Until(() => Server.Phone.Sent.Count == 2, AppDriver.DefaultTimeout, () => "The phone didn't get the GIF.");
        string echoId           = Server.Phone.Chats.Page("c-media", 2, null).Page.Single(m => m.MessageInfo.Any(i => i.MediaContent is not null)).MessageID;
        AutomationElement photo = App.Find("Bubble.Photo." + echoId);
        WaitForStatus(photo, Full);
        App.WaitForWindow(AppInfo.WindowTitle, AppDriver.DefaultTimeout).SetForeground();

        // Every 16 rows of the GIF hold a red and a blue stripe. The sharp GIF shows a clear red in a run of 24 rows.
        // The blurred thumbnail under the GIF shows only purple.
        System.Drawing.Rectangle box = photo.BoundingRectangle;
        Assert.AreEqual(1.0, (double)box.Width / box.Height, 0.03, $"The square GIF's box {box} isn't square.");
        foreach (int y in new[] { box.Y + (box.Height / 2), box.Bottom - 30 })
        {
            Wait.Until(() => ShowsRed(box.X + (box.Width / 2), y), AppDriver.DefaultTimeout, () => $"The GIF doesn't fill its box {box}: the rows from y {y} show only the blur.");
        }

        static bool ShowsRed(int x, int y)
        {
            using FlaUI.Core.Capturing.CaptureImage capture = FlaUI.Core.Capturing.Capture.Rectangle(new System.Drawing.Rectangle(x, y, 1, 24));
            return Enumerable.Range(0, 24).Select(row => capture.Bitmap.GetPixel(0, row)).Any(c => c.R > 180 && c.B < 80);
        }
    }

    /// <summary>
    /// A reply to a photo quotes it with the thumbnail and the word "Image", not its text. A reply started from here
    /// shows the same in the reply chip over the message box.
    /// </summary>
    [TestMethod]
    public async Task ReplyToPhoto_QuoteShowsThumbnailAndImage()
    {
        await OpenMediaChatAsync();
        Message photo = Server.Phone.PushIncomingMedia("c-media", "image/png", Png(64, 48, SplitColors), "beach.png");
        WaitForStatus(App.Find("Bubble.Photo." + photo.MessageID), Full);

        Message reply = Server.Phone.PushIncoming("c-media", "Nice", replyToId: photo.MessageID);
        App.WaitForText("Quote." + reply.MessageID, ChatCopy.QuoteImage);
        WaitForStatus(App.Find("QuoteThumb." + reply.MessageID), "Thumb");

        OpenMenu(App.Find("Bubble.Photo." + photo.MessageID));
        App.Find("Bubble.Reply").Patterns.Invoke.Pattern.Invoke();
        App.WaitForText("Chat.ReplyingTo", ChatCopy.QuoteImage);
        WaitForStatus(App.Find("Chat.ReplyingToThumb"), "Thumb");
    }

    /// <summary>
    /// The chat has 30 photos, and every fifth message is a GIF. Fast scrolling up and down does not crash the app
    /// and does not log an unhandled error. Rows recycle and photos resize. Version 0.6.2 crashed here with
    /// 0xc000027b. Windows refused the visual of the photo clip with E_ACCESSDENIED inside SizeChanged and x:Bind
    /// callbacks on recycled rows.
    /// </summary>
    [TestMethod]
    public async Task ManyPhotos_FastScroll_NoCrash()
    {
        await OpenMediaChatAsync();

        // The loop pushes 30 messages. Every fifth message is a GIF. The photos have mixed shapes.
        Message last = null!;
        for (int i = 0; i < 30; i++)
        {
            last = i % 5 == 4
                ? Server.Phone.PushIncomingMedia("c-media", "image/gif", TwoFrameGif, $"party-{i}.gif")
                : Server.Phone.PushIncomingMedia("c-media", "image/png", Png(60 + (i * 9), 200 - (i * 4), SplitColors), $"photo-{i}.png");
        }

        WaitForStatus(App.Find("Bubble.Photo." + last.MessageID), Full);

        AutomationElement list = App.Find("Chat.Messages");
        var scroll             = list.Patterns.Scroll.Pattern;
        for (int round = 0; round < 8; round++)
        {
            scroll.SetScrollPercent(-1, 0);
            Thread.Sleep(60);
            scroll.SetScrollPercent(-1, 50);
            Thread.Sleep(60);
            scroll.SetScrollPercent(-1, 100);
            Thread.Sleep(60);
        }

        System.Drawing.Rectangle box = list.BoundingRectangle;
        Mouse.Position               = new System.Drawing.Point(box.Left + (box.Width / 2), box.Top + (box.Height / 2));
        for (int round = 0; round < 6; round++)
        {
            Mouse.Scroll(15);
            Thread.Sleep(40);
            Mouse.Scroll(-15);
            Thread.Sleep(40);
        }

        Thread.Sleep(1000);
        Assert.IsNotNull(App.TryFind("Chat.Draft"), "The app closed while scrolling the photos.");
        string log = ReadLog();
        Assert.IsFalse(log.Contains("Unhandled error", StringComparison.Ordinal), "Scrolling the photos logged an unhandled error.");
        Assert.IsFalse(log.Contains("Media clip failed", StringComparison.Ordinal), "A photo's clip failed while scrolling.");
    }

    /// <summary>
    /// Bubbles load only the parts that their message uses, and rows recycle between messages. A chat has a photo, a
    /// voice message and 40 texts. The test scrolls away and back. The photo and the voice message still show their
    /// parts. No text bubble shows a part.
    /// </summary>
    [TestMethod]
    public async Task Bubble_Recycled_ShowsRightParts()
    {
        await OpenMediaChatAsync();

        Message photo = Server.Phone.PushIncomingMedia("c-media", "image/png", Png(300, 200, SplitColors), "recycle.png");
        Message voice = Server.Phone.PushIncomingMedia("c-media", "audio/mp4", await VoiceFixtureAsync(), "Voice message.m4a");
        WaitForStatus(App.Find("Bubble.Photo." + photo.MessageID), Full);
        WaitForStatus(App.Find("Bubble.Voice." + voice.MessageID), "Ready");

        var texts = new List<string>();
        for (int i = 0; i < 40; i++)
        {
            texts.Add(Server.Phone.PushIncoming("c-media", "line " + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).MessageID);
        }

        App.Find("Bubble." + texts[^1]);

        AutomationElement list = App.Find("Chat.Messages");
        var scroll             = list.Patterns.Scroll.Pattern;
        for (int round = 0; round < 2; round++)
        {
            scroll.SetScrollPercent(-1, 0);
            Thread.Sleep(500);
            AssertParts(list, photo.MessageID, voice.MessageID, texts);
            scroll.SetScrollPercent(-1, 100);
            Thread.Sleep(500);
            AssertParts(list, photo.MessageID, voice.MessageID, texts);
        }

        scroll.SetScrollPercent(-1, 0);
        WaitForStatus(App.Find("Bubble.Photo." + photo.MessageID), Full);
        AutomationElement length = App.Find("Bubble.Voice." + voice.MessageID);
        WaitForStatus(length, "Ready");
        Assert.AreEqual("0:03", AppDriver.SafeName(length), "The voice message lost its length.");
        App.Find("Voice.Play." + voice.MessageID);
        Assert.IsFalse(ReadLog().Contains("Unhandled error", StringComparison.Ordinal), "Recycling the rows logged an unhandled error.");

        // No text bubble shows a part. The photo shows only its photo part and the voice message only its voice parts.
        // The seeded messages of the chat are not checked.
        static void AssertParts(AutomationElement list, string photoId, string voiceId, List<string> texts)
        {
            var ids = new List<string>();
            AppDriver.Search(list, e =>
            {
                if (e.Properties.AutomationId.ValueOrDefault is { Length: > 0 } id)
                {
                    ids.Add(id);
                }

                return false;
            });

            string[] parts = ["Bubble.Photo.", "Bubble.Video.", "Bubble.File.", "Bubble.Voice.", "Voice.Play.", "Voice.Wave.", "Preview.", "QuoteJump.", "Reactions.", "Upload."];
            foreach (string id in ids)
            {
                string? part = parts.FirstOrDefault(p => id.StartsWith(p, StringComparison.Ordinal));
                if (part is null)
                {
                    continue;
                }

                string owner = id[part.Length..];
                bool wrong   = texts.Contains(owner)
                    || (owner == photoId && part != "Bubble.Photo.")
                    || (owner == voiceId && !part.Contains("Voice", StringComparison.Ordinal));
                Assert.IsFalse(wrong, $"{id} showed on a bubble whose message doesn't use it.");
            }
        }
    }

    /// <summary>
    /// A GIF on the clipboard in the GIF format pastes as that GIF, not as the flat bitmap. A browser copies an image
    /// this way, beside the plain bitmap.
    /// </summary>
    [TestMethod]
    public async Task Paste_GifFormat_BeatsBitmap()
    {
        await OpenMediaChatAsync();

        string gif = WriteFile("party.gif", OnePixelGif);
        PasteIntoDraft("format GIF " + gif, "bitmap " + gif);
        App.Find("Chat.Attachment.1");

        App.Find("Chat.Send").Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => Server.Phone.Sent.Count == 1, AppDriver.DefaultTimeout, () => $"The phone got {Server.Phone.Sent.Count} sends, not the GIF.");
        MediaContent media = Server.Phone.Sent[0].MessagePayload.MessageInfo.Single().MediaContent;
        Assert.AreEqual("image/gif", media.MimeType, "The pasted GIF went as another type.");
        Assert.AreEqual(OnePixelGif.LongLength, media.Size, "The pasted GIF wasn't sent byte for byte.");
    }

    /// <summary>
    /// Pasted text goes into the message box and makes no chip.
    /// </summary>
    [TestMethod]
    public async Task Paste_Text_InsertsText()
    {
        await OpenMediaChatAsync();

        PasteIntoDraft("text see you there");

        AutomationElement draft = App.Find("Chat.Draft");
        Wait.Until(() => draft.Patterns.Value.Pattern.Value.Value == "see you there", AppDriver.DefaultTimeout,
            () => $"The message box holds '{draft.Patterns.Value.Pattern.Value.Value}'.");
        Assert.IsNull(App.TryFind("Chat.Attachment.1"), "Pasted text made a chip.");
    }

    /// <summary>
    /// A screenshot, which is a bitmap on the clipboard, pastes as a PNG photo chip. A copied video file pastes as a
    /// video chip. The video sends as <c>video/mp4</c>, not as a generic file.
    /// </summary>
    [TestMethod]
    public async Task Paste_ScreenshotAndVideo_SendAsPhotoAndVideo()
    {
        await OpenMediaChatAsync();

        PasteIntoDraft("bitmap " + WriteFile("shot.png", Png(30, 20, (_, _, _) => (200, 40, 40))));
        App.Find("Chat.Attachment.1");
        PasteIntoDraft("file " + WriteFile("clip.mp4", System.Text.Encoding.UTF8.GetBytes("not really a video")));
        Assert.AreEqual("clip.mp4", AppDriver.SafeName(App.Find("Chat.Attachment.2")), "The video chip isn't named by the file name.");

        App.Find("Chat.Send").Patterns.Invoke.Pattern.Invoke();
        string[] mimes = [];
        Wait.Until(() => (mimes = [.. Server.Phone.Sent.SelectMany(s => s.MessagePayload.MessageInfo).Select(i => i.MediaContent?.MimeType ?? string.Empty).Where(m => m.Length > 0)]).Length == 2,
            AppDriver.DefaultTimeout, () => $"The phone got {mimes.Length} attachments, not 2.");
        Array.Sort(mimes, StringComparer.Ordinal);
        Assert.AreEqual("image/png, video/mp4", string.Join(", ", mimes), "The screenshot and the video went with other types.");
    }

    /// <summary>
    /// Ctrl + Shift + a opens the picker for any file. Ctrl + Shift + p opens the photo picker, and its pick becomes
    /// a chip.
    /// </summary>
    [TestMethod]
    public async Task CtrlShiftA_OpensPicker()
    {
        await OpenMediaChatAsync();
        App.Find("Chat.Draft").Focus();
        string opened       = Path.Combine(App.DataDir, "picker.txt");
        List<string> expect = [];

        // A global hotkey of another app takes Ctrl + Shift + a before any window sees it. Then the test tries only
        // Ctrl + Shift + p.
        if (HotkeyFree(VirtualKeyShort.KEY_A))
        {
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_A);
            expect.Add("files");
            Wait.Until(() => File.Exists(opened) && File.ReadAllLines(opened).SequenceEqual(expect), AppDriver.DefaultTimeout,
                () => "Ctrl + Shift + a didn't open the file picker.");
        }
        else
        {
            TestContext.WriteLine("Ctrl + Shift + a is another app's global hotkey on this PC; only Ctrl + Shift + p was tried.");
        }

        Pick(("blue.png", Png(20, 20, (_, _, _) => (40, 60, 220))));
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_P);
        expect.Add("photos");
        Wait.Until(() => File.Exists(opened) && File.ReadAllLines(opened).SequenceEqual(expect), AppDriver.DefaultTimeout,
            () => "Ctrl + Shift + p didn't open the photo picker.");
        Assert.AreEqual("blue.png", AppDriver.SafeName(App.Find("Chat.Attachment.1")), "The photo picked didn't become a chip.");
    }

    /// <summary>
    /// A received voice message shows its length. The app reads the length from the audio, because the proto has none.
    /// The play button plays and pauses the message, and its name changes between Play and Pause.
    /// </summary>
    [TestMethod]
    public async Task ReceivedVoice_PlayPause_ShowsLength()
    {
        await OpenMediaChatAsync();

        Message message          = Server.Phone.PushIncomingMedia("c-media", "audio/mp4", await VoiceFixtureAsync(), "Voice message.m4a");
        AutomationElement length = App.Find("Bubble.Voice." + message.MessageID);
        WaitForStatus(length, "Ready");
        Assert.AreEqual("0:03", AppDriver.SafeName(length), "The voice message shows another length.");

        AutomationElement play = App.Find("Voice.Play." + message.MessageID);
        Assert.AreEqual(ChatCopy.Play, AppDriver.SafeName(play), "The play button has another name.");
        play.Patterns.Invoke.Pattern.Invoke();
        WaitForStatus(play, "Playing");
        Assert.AreEqual(ChatCopy.Pause, AppDriver.SafeName(play), "The playing message's button isn't Pause.");
        WaitForPlayback();

        play.Patterns.Invoke.Pattern.Invoke();
        WaitForStatus(play, "Paused");
        Assert.AreEqual(ChatCopy.Play, AppDriver.SafeName(play), "The paused message's button isn't Play.");
    }

    /// <summary>
    /// Open on a playing voice message stops the player of the chat. The app then opens the audio file in the default
    /// app. The test hook notes the path instead.
    /// </summary>
    [TestMethod]
    public async Task Open_Voice_StopsPlayerAndLaunchesFile()
    {
        await OpenMediaChatAsync();

        Message message          = Server.Phone.PushIncomingMedia("c-media", "audio/mp4", await VoiceFixtureAsync(), "Voice message.m4a");
        AutomationElement length = App.Find("Bubble.Voice." + message.MessageID);
        WaitForStatus(length, "Ready");
        AutomationElement play = App.Find("Voice.Play." + message.MessageID);
        play.Patterns.Invoke.Pattern.Invoke();
        WaitForStatus(play, "Playing");

        OpenMenu(length);
        App.Find("Bubble.Open").Patterns.Invoke.Pattern.Invoke();

        string launched = Path.Combine(App.DataDir, "launched.txt");
        Wait.Until(() => File.Exists(launched), AppDriver.DefaultTimeout, () => "Open on the voice message launched nothing.");
        string path = File.ReadAllLines(launched)[^1];
        Assert.IsFalse(path.EndsWith(" picker", StringComparison.Ordinal), "Open showed the app picker.");
        Assert.AreEqual(".m4a", Path.GetExtension(path), "The launched file is not the audio of the voice message.");
        Assert.IsTrue(path.StartsWith(App.DataDir, StringComparison.OrdinalIgnoreCase), $"The file was written outside the app's private folder: {path}.");
        Wait.Until(() => AppDriver.SafeName(play) == ChatCopy.Play, AppDriver.DefaultTimeout, () => "The player of the chat kept playing after Open.");
    }

    /// <summary>
    /// The mic records, and the microphone of the test hook copies the fixture. Stop puts the recording in the preview
    /// chip with its length, joined to the top of the message box. Send sends it as "Voice message.m4a" with type
    /// audio/mp4, and the temp file is gone after.
    /// </summary>
    [TestMethod]
    public async Task Record_StopSend_SendsAudioMp4()
    {
        await FakeMicrophoneAsync();
        await OpenMediaChatAsync();
        Assert.AreEqual(ChatCopy.RecordVoiceMessage, AppDriver.SafeName(App.Find("Chat.Record")), "The voice message button has another name.");

        App.Find("Chat.Record").Patterns.Invoke.Pattern.Invoke();
        AutomationElement timer = App.Find("Chat.RecordTimer");
        Wait.Until(() => VoiceTempFiles().Length == 1, AppDriver.DefaultTimeout, () => "Recording wrote no temp file.");

        // The level of the fake recorder follows a wave, so the live waveform moves. The timer runs.
        string levelFile     = Path.Combine(App.DataDir, "record-level.txt");
        HashSet<string> seen = [];
        Wait.Until(() =>
        {
            string level = File.Exists(levelFile) ? ReadShared(levelFile) : string.Empty;
            if (double.TryParse(level, System.Globalization.CultureInfo.InvariantCulture, out double value) && value > 0)
            {
                seen.Add(level);
            }

            return seen.Count >= 3;
        }, AppDriver.DefaultTimeout, () => $"The live waveform didn't move: levels seen {string.Join(", ", seen)}.");
        Wait.Until(() => AppDriver.SafeName(timer) == "0:01", AppDriver.DefaultTimeout, () => $"The timer stayed '{AppDriver.SafeName(timer)}'.");
        App.Find("Chat.StopRecording").Patterns.Invoke.Pattern.Invoke();

        AutomationElement length = App.Find("Chat.VoiceLength");
        Wait.Until(() => AppDriver.SafeName(length) == "0:03", AppDriver.DefaultTimeout, () => $"The preview chip shows '{AppDriver.SafeName(length)}', not 0:03.");
        AssertJoinedToDraft("Chat.AttachStrip");
        Assert.AreEqual(ChatCopy.Play, AppDriver.SafeName(App.Find("Chat.VoicePlay")), "The preview's play button has another name.");
        App.Find("Chat.VoicePlay").Patterns.Invoke.Pattern.Invoke();
        WaitForPlayback();

        App.Find("Chat.Send").Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => Server.Phone.Sent.Count == 1, AppDriver.DefaultTimeout, () => $"The phone got {Server.Phone.Sent.Count} sends, not the voice message.");
        MediaContent media = Server.Phone.Sent[0].MessagePayload.MessageInfo.Single().MediaContent;
        Assert.AreEqual("Voice message.m4a", media.MediaName, "The voice message went with another name.");
        Assert.AreEqual("audio/mp4", media.MimeType, "The voice message went with another type.");
        Wait.Until(() => App.TryFind("Chat.VoiceLength") is null, AppDriver.DefaultTimeout, () => "The preview chip stayed after Send.");
        Assert.IsEmpty(VoiceTempFiles(), "The recording's temp file outlived the send.");
    }

    /// <summary>
    /// The live waveform grows up and down from one fixed center line. The owner reported: "the middle line shifts
    /// when recording gets loud". The bounds stay the same between a quiet and a loud level, and no bar strays from
    /// the center line.
    /// </summary>
    /// <remarks>
    /// The level of the fake microphone follows a wave, so both a quiet and a loud level come by. The app test hook
    /// writes the drift of the bars to <c>record-drift.txt</c>. It measures the drift on every tick from the last
    /// layout.
    /// </remarks>
    [TestMethod]
    public async Task Record_Waveform_KeepsCenterLine()
    {
        await FakeMicrophoneAsync();
        await OpenMediaChatAsync();

        App.Find("Chat.Record").Patterns.Invoke.Pattern.Invoke();
        AutomationElement wave = App.Find("Chat.RecordWave");

        string levelFile                = Path.Combine(App.DataDir, "record-level.txt");
        string driftFile                = Path.Combine(App.DataDir, "record-drift.txt");
        System.Drawing.Rectangle? quiet = null;
        System.Drawing.Rectangle? loud  = null;
        double worst                    = 0;
        Wait.Until(() =>
        {
            if (File.Exists(driftFile) && double.TryParse(ReadShared(driftFile), System.Globalization.CultureInfo.InvariantCulture, out double drift))
            {
                worst = Math.Max(worst, drift);
            }

            if (!File.Exists(levelFile) || !double.TryParse(ReadShared(levelFile), System.Globalization.CultureInfo.InvariantCulture, out double level))
            {
                return false;
            }

            quiet ??= level < 0.2 ? wave.BoundingRectangle : null;
            loud  ??= level > 0.7 ? wave.BoundingRectangle : null;
            return quiet is not null && loud is not null;
        }, AppDriver.DefaultTimeout, () => $"The levels never went both quiet and loud (quiet {quiet}, loud {loud}).");

        Assert.IsLessThanOrEqualTo(1, Math.Abs(quiet!.Value.Top - loud!.Value.Top), $"The waveform moved: quiet {quiet}, loud {loud}.");
        Assert.IsLessThanOrEqualTo(1, Math.Abs(quiet.Value.Height - loud.Value.Height), $"The waveform changed height: quiet {quiet}, loud {loud}.");
        Assert.IsLessThan(0.05, worst, $"A bar strayed {worst} px from the center line.");
    }

    /// <summary>
    /// The live waveform fills the free space between the timer and the buttons of the recording. A wider window gives
    /// it more room. The owner asked: "the waveform should expand to that".
    /// </summary>
    [TestMethod]
    public async Task Record_Waveform_GrowsWithWindow()
    {
        await FakeMicrophoneAsync();
        await OpenMediaChatAsync();

        App.Find("Chat.Record").Patterns.Invoke.Pattern.Invoke();
        AutomationElement wave   = App.Find("Chat.RecordWave");
        AutomationElement cancel = App.Find("Chat.CancelRecording");
        Assert.IsGreaterThanOrEqualTo(0, cancel.BoundingRectangle.Left - wave.BoundingRectangle.Right, "The waveform runs under Cancel recording.");
        int before = wave.BoundingRectangle.Width;

        Window window                = App.WaitForWindow(AppInfo.WindowTitle, AppDriver.DefaultTimeout);
        System.Drawing.Rectangle box = window.BoundingRectangle;
        window.Patterns.Transform.Pattern.Resize(box.Width + 300, box.Height);

        Wait.Until(() => wave.BoundingRectangle.Width >= before + 200, AppDriver.DefaultTimeout,
            () => $"The waveform stayed {wave.BoundingRectangle.Width} px wide (was {before}) in a window 300 px wider.");
    }

    /// <summary>
    /// The buttons of the recording bar keep the spacing of the message box. The owner reported: "the buttons do not
    /// match the spacing of the composer bar". Cancel recording, Pause and Done sit side by side like the mic and
    /// Send. Done is as far from the right edge of the box as Send.
    /// </summary>
    [TestMethod]
    public async Task Record_Buttons_MatchComposerSpacing()
    {
        await FakeMicrophoneAsync();
        await OpenMediaChatAsync();

        System.Drawing.Rectangle box  = App.Find("Chat.Draft").BoundingRectangle;
        System.Drawing.Rectangle mic  = App.Find("Chat.Record").BoundingRectangle;
        System.Drawing.Rectangle send = App.Find("Chat.Send").BoundingRectangle;
        int composerGap               = send.Left - mic.Right;
        int composerEdge              = box.Right - send.Right;

        App.Find("Chat.Record").Patterns.Invoke.Pattern.Invoke();
        System.Drawing.Rectangle cancel = App.Find("Chat.CancelRecording").BoundingRectangle;
        System.Drawing.Rectangle pause  = App.Find("Chat.RecordPause").BoundingRectangle;
        System.Drawing.Rectangle done   = App.Find("Chat.StopRecording").BoundingRectangle;

        Assert.IsLessThanOrEqualTo(1, Math.Abs((pause.Left - cancel.Right) - composerGap), $"Cancel to Pause is {pause.Left - cancel.Right} px, the mic to Send {composerGap} px.");
        Assert.IsLessThanOrEqualTo(1, Math.Abs((done.Left - pause.Right) - composerGap), $"Pause to Done is {done.Left - pause.Right} px, the mic to Send {composerGap} px.");
        Assert.IsLessThanOrEqualTo(1, Math.Abs((box.Right - done.Right) - composerEdge), $"Done is {box.Right - done.Right} px from the edge, Send {composerEdge} px.");
        Assert.AreEqual(send.Size, done.Size, "Done isn't the size of Send.");
    }

    /// <summary>
    /// Pause holds the timer and the live waveform still and becomes Resume. The test reaches Pause from Done with
    /// Shift + Tab and presses it with Space. Resume counts on from the held time. Done after a resume still lands in
    /// the preview chip.
    /// </summary>
    [TestMethod]
    public async Task Record_PauseResume_TimerHoldsThenCountsOn()
    {
        await FakeMicrophoneAsync();
        await OpenMediaChatAsync();

        App.Find("Chat.Record").Patterns.Invoke.Pattern.Invoke();
        AutomationElement timer = App.Find("Chat.RecordTimer");
        AutomationElement pause = App.Find("Chat.RecordPause");
        Wait.Until(() => AppDriver.SafeName(timer) == "0:01", AppDriver.DefaultTimeout, () => $"The timer stayed '{AppDriver.SafeName(timer)}'.");
        Assert.AreEqual(ChatCopy.Pause, AppDriver.SafeName(pause), "The pause button has another name.");
        System.Drawing.Rectangle timerBox = timer.BoundingRectangle;

        // Focus starts on Done. Pause is the control just before it.
        Wait.Until(() => App.Find("Chat.StopRecording").Properties.HasKeyboardFocus.ValueOrDefault, AppDriver.DefaultTimeout, () => "Done didn't get focus.");
        Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
        Wait.Until(() => pause.Properties.HasKeyboardFocus.ValueOrDefault, AppDriver.DefaultTimeout, () => "Shift + Tab from Done didn't reach Pause.");
        Keyboard.Type(VirtualKeyShort.SPACE);
        Wait.Until(() => AppDriver.SafeName(pause) == ChatCopy.Resume, AppDriver.DefaultTimeout, () => $"Pause didn't become Resume: '{AppDriver.SafeName(pause)}'.");

        string levelFile  = Path.Combine(App.DataDir, "record-level.txt");
        string heldTime   = AppDriver.SafeName(timer);
        string heldLevel  = ReadShared(levelFile);
        Thread.Sleep(2500);
        Assert.AreEqual(heldTime, AppDriver.SafeName(timer), "The timer ran while paused.");
        Assert.AreEqual(heldLevel, ReadShared(levelFile), "The live waveform moved while paused.");

        pause.Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => AppDriver.SafeName(pause) == ChatCopy.Pause, AppDriver.DefaultTimeout, () => "Resume didn't become Pause.");
        string next = heldTime == "0:01" ? "0:02" : "0:03";
        Wait.Until(() => AppDriver.SafeName(timer) == next, AppDriver.DefaultTimeout, () => $"The timer didn't count on to {next}: '{AppDriver.SafeName(timer)}'.");
        Assert.AreEqual(timerBox, timer.BoundingRectangle, "The timer changed size as it counted, which moves the live waveform.");

        App.Find("Chat.StopRecording").Patterns.Invoke.Pattern.Invoke();
        AutomationElement length = App.Find("Chat.VoiceLength");
        Wait.Until(() => AppDriver.SafeName(length) == "0:03", AppDriver.DefaultTimeout, () => $"The preview chip shows '{AppDriver.SafeName(length)}', not 0:03.");
    }

    /// <summary>
    /// A recording whose file cannot finish is not lost silently. The "unfinished" microphone of the test hook makes
    /// this case. Done shows "Couldn't save this recording. Try again." over the chips, the mic is back and the temp
    /// file is gone.
    /// </summary>
    [TestMethod]
    public async Task Record_DoneFails_SaysSo()
    {
        await File.WriteAllTextAsync(Path.Combine(App.DataDir, "microphone.txt"), "unfinished");
        await OpenMediaChatAsync();

        App.Find("Chat.Record").Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => VoiceTempFiles().Length == 1, AppDriver.DefaultTimeout, () => "Recording wrote no temp file.");
        App.Find("Chat.StopRecording").Patterns.Invoke.Pattern.Invoke();

        AutomationElement note = App.Find("Chat.AttachError");
        Wait.Until(() => AppDriver.SafeName(note) == ChatCopy.RecordingFailed, AppDriver.DefaultTimeout, () => $"The failed recording said '{AppDriver.SafeName(note)}'.");
        Wait.Until(() => App.TryFind("Chat.StopRecording") is null, AppDriver.DefaultTimeout, () => "The recording bar stayed after the failure.");
        Assert.IsNull(App.TryFind("Chat.VoiceLength"), "A failed recording left a preview chip.");
        Assert.IsEmpty(VoiceTempFiles(), "A failed recording left its temp file.");
        Assert.IsTrue(App.Find("Chat.Record").IsEnabled, "The mic isn't back after the failure.");
    }

    /// <summary>
    /// Closing the window during a recording drops the recording with its file. The reopened chat is back at the mic.
    /// Before the fix, the kept chat stayed in the recording state with no recorder. Its bar came back with a Done
    /// that did nothing.
    /// </summary>
    [TestMethod]
    public async Task Record_CloseWindow_ReopensAtMic()
    {
        await FakeMicrophoneAsync();
        await OpenMediaChatAsync();

        App.Find("Chat.Record").Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => VoiceTempFiles().Length == 1, AppDriver.DefaultTimeout, () => "Recording wrote no temp file.");
        App.Find("Chat.RecordTimer");

        CloseMainWindow();
        Tray.LeftClick();
        App.Find("Chat.Record");
        Wait.Until(() => App.TryFind("Chat.StopRecording") is null, AppDriver.DefaultTimeout, () => "The reopened chat still shows the recording bar.");
        Assert.IsEmpty(VoiceTempFiles(), "Closing the window kept the recording's temp file.");
    }

    /// <summary>
    /// Cancel recording drops the recording: the temp file is deleted, nothing is sent and the mic is back.
    /// </summary>
    [TestMethod]
    public async Task Record_Cancel_DeletesTemp()
    {
        await FakeMicrophoneAsync();
        await OpenMediaChatAsync();

        App.Find("Chat.Record").Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => VoiceTempFiles().Length == 1, AppDriver.DefaultTimeout, () => "Recording wrote no temp file.");
        Assert.AreEqual(ChatCopy.CancelRecording, AppDriver.SafeName(App.Find("Chat.CancelRecording")), "Cancel recording has another name.");
        Assert.AreEqual(ChatCopy.Done, AppDriver.SafeName(App.Find("Chat.StopRecording")), "Done has another name.");

        App.Find("Chat.CancelRecording").Patterns.Invoke.Pattern.Invoke();
        Wait.Until(() => VoiceTempFiles().Length == 0, AppDriver.DefaultTimeout, () => "Cancel recording kept the temp file.");
        Wait.Until(() => App.TryFind("Chat.StopRecording") is null, AppDriver.DefaultTimeout, () => "The recording bar stayed after Cancel.");
        Assert.IsNull(App.TryFind("Chat.VoiceLength"), "A canceled recording left a preview chip.");
        Assert.IsEmpty(Server.Phone.Sent, "Cancel recording sent something.");
    }

    /// <summary>
    /// With microphone access off, the mic shows the microphone dialog of the app with its title and text. No
    /// recording starts. Cancel closes the dialog and opens nothing.
    /// </summary>
    [TestMethod]
    public async Task MicDenied_ShowsMicrophoneDialog()
    {
        File.WriteAllText(Path.Combine(App.DataDir, "microphone.txt"), "denied");
        await OpenMediaChatAsync();

        App.Find("Chat.Record").Patterns.Invoke.Pattern.Invoke();
        AutomationElement dialog = App.Find("Dialog.Microphone");
        foreach (string text in (string[])[ChatCopy.MicrophoneTitle, ChatCopy.MicrophoneText])
        {
            Wait.Until(() => AppDriver.Search(dialog, e => AppDriver.SafeName(e) == text) is not null, AppDriver.DefaultTimeout,
                () => $"The microphone dialog didn't show '{text}'.");
        }

        Assert.IsNull(App.TryFind("Chat.StopRecording"), "A recording started with the microphone off.");
        Assert.IsEmpty(VoiceTempFiles(), "A refused recording left a temp file.");

        DialogButton(dialog, ChatCopy.Cancel).Patterns.Invoke.Pattern.Invoke();
        WaitForGone("Dialog.Microphone");
        Assert.IsFalse(File.Exists(Path.Combine(App.DataDir, "launched.txt")), "Cancel opened something.");
        Assert.IsTrue(App.Find("Chat.Record").IsEnabled, "The mic isn't back after Cancel.");
    }

    /// <summary>
    /// Open settings in the microphone dialog opens the microphone privacy page of Windows. The test hook notes the
    /// address instead of launching it.
    /// </summary>
    [TestMethod]
    public async Task MicDenied_OpenSettings_OpensMicrophonePage()
    {
        File.WriteAllText(Path.Combine(App.DataDir, "microphone.txt"), "denied");
        await OpenMediaChatAsync();

        App.Find("Chat.Record").Patterns.Invoke.Pattern.Invoke();
        DialogButton(App.Find("Dialog.Microphone"), ChatCopy.OpenSettings).Patterns.Invoke.Pattern.Invoke();
        string launched = Path.Combine(App.DataDir, "launched.txt");
        Wait.Until(() => File.Exists(launched), AppDriver.DefaultTimeout, () => "Open settings opened nothing.");
        Assert.AreEqual("ms-settings:privacy-microphone", File.ReadAllLines(launched)[^1], "Open settings opened another page.");
    }

    // The microphone of the test hook records the voice fixture.
    private async Task FakeMicrophoneAsync()
    {
        string fixture = Path.Combine(App.DataDir, "voice-fixture.m4a");
        await File.WriteAllBytesAsync(fixture, await VoiceFixtureAsync());
        await File.WriteAllTextAsync(Path.Combine(App.DataDir, "microphone.txt"), fixture);
    }

    // The voice player must really play: its state is Playing, its position passes 0.3 s and its length is known. It
    // must play as Media. A communications stream goes to the communications device, which is silent on the speakers
    // of the owner.
    private void WaitForPlayback()
    {
        string state  = Path.Combine(App.DataDir, "voice-player.txt");
        string failed = Path.Combine(App.DataDir, "voice-failed.txt");
        string last   = string.Empty;
        Wait.Until(() =>
        {
            Assert.IsFalse(File.Exists(failed), $"The voice player failed: {(File.Exists(failed) ? File.ReadAllText(failed) : string.Empty)}.");
            last = File.Exists(state) ? ReadShared(state) : string.Empty;
            string[] parts = last.Split(' ');
            return parts.Length == 4
                && parts[0] == "Playing"
                && double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) > 0.3
                && double.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) > 0
                && parts[3] == "Media";
        }, AppDriver.DefaultTimeout, () => $"The voice player never played: '{last}'.");
    }

    // The app can hold the file open for writing, so the read shares the file with the writer.
    private static string ReadShared(string path)
    {
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd();
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }

    private string[] VoiceTempFiles()
    {
        string folder = Path.Combine(App.DataDir, "Temp", "Media");
        return Directory.Exists(folder) ? Directory.GetFiles(folder, "voice-*.m4a") : [];
    }

    /// <summary>
    /// Makes a voice message of 3 seconds: a tone that swells and fades, so the waveform has a shape. The audio is
    /// 8 kHz mono. The Windows transcoder encodes it to M4A/AAC as the recorder of the app does.
    /// </summary>
    /// <returns>The bytes of the M4A file.</returns>
    internal static async Task<byte[]> VoiceFixtureAsync()
    {
        const int Rate    = 8000;
        const int Seconds = 3;

        using var wav    = new MemoryStream();
        using var writer = new BinaryWriter(wav);
        int samples      = Rate * Seconds;
        writer.Write("RIFF"u8);
        writer.Write(36 + (samples * 2));
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Rate);
        writer.Write(Rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * 2);
        for (int i = 0; i < samples; i++)
        {
            double swell = Math.Sin(Math.PI * i / samples);
            writer.Write((short)(12000 * swell * Math.Sin(2 * Math.PI * 300 * i / Rate)));
        }

        writer.Flush();

        using var source = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using var target = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await source.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(wav.ToArray()));
        source.Seek(0);
        var profile  = Windows.Media.MediaProperties.MediaEncodingProfile.CreateM4a(Windows.Media.MediaProperties.AudioEncodingQuality.Low);
        var prepared = await new Windows.Media.Transcoding.MediaTranscoder().PrepareStreamTranscodeAsync(source, target, profile);
        Assert.IsTrue(prepared.CanTranscode, $"Windows can't make the voice fixture: {prepared.FailureReason}.");
        await prepared.TranscodeAsync();

        using var m4a = new MemoryStream();
        target.Seek(0);
        await System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(target).CopyToAsync(m4a);
        return m4a.ToArray();
    }

    // Whether Ctrl + Shift + the key is free. When another app holds it as a global hotkey, Windows hands the key to
    // that app.
    private static bool HotkeyFree(VirtualKeyShort key)
    {
        const uint ControlShiftNoRepeat = 0x0002 | 0x0004 | 0x4000;
        const int ProbeId               = 0x7A11;

        if (!RegisterHotKey(IntPtr.Zero, ProbeId, ControlShiftNoRepeat, (uint)key))
        {
            return false;
        }

        UnregisterHotKey(IntPtr.Zero, ProbeId);
        return true;
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(IntPtr window, int id);

    // The test hook clipboard holds the lines. TestHooks.PasteContentAsync reads them. Then Ctrl + V pastes in the
    // message box.
    private void PasteIntoDraft(params string[] clipboard)
    {
        File.WriteAllLines(Path.Combine(App.DataDir, "paste.txt"), clipboard);
        App.Find("Chat.Draft").Focus();
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_V);
        Wait.Until(() => !File.Exists(Path.Combine(App.DataDir, "paste.txt")), AppDriver.DefaultTimeout, () => "The paste never read the clipboard.");
    }

    // Each file goes in its own folder under the data folder.
    private string WriteFile(string name, byte[] bytes)
    {
        string folder = Path.Combine(App.DataDir, "pastes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // Writes the files for the next pick of the app. The test hook answers the picker with them.
    private void Pick(params (string Name, byte[] Bytes)[] files)
    {
        string folder = Path.Combine(App.DataDir, "picks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        List<string> paths = [];
        foreach ((string name, byte[] bytes) in files)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllBytes(path, bytes);
            paths.Add(path);
        }

        File.WriteAllLines(Path.Combine(App.DataDir, "pick.txt"), paths);
    }

    // Opens the bubble menu of a photo or file card from the keyboard: Shift + F10 on the focused part.
    private void OpenMenu(AutomationElement part)
    {
        App.WaitForWindow(AppInfo.WindowTitle, AppDriver.DefaultTimeout).SetForeground();
        part.Focus();
        Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.F10);
    }

    // The test hook notes the last file that the Windows app picker launched: the path, then " picker".
    private string LaunchedWithPicker(string what)
    {
        const string Picker = " picker";
        string launched     = Path.Combine(App.DataDir, "launched.txt");
        Wait.Until(() => File.Exists(launched), AppDriver.DefaultTimeout, () => $"{what} launched nothing.");
        string line = File.ReadAllLines(launched)[^1];
        Assert.IsTrue(line.EndsWith(Picker, StringComparison.Ordinal), $"{what} launched '{line}' without the app picker.");
        return line[..^Picker.Length];
    }

    // Two halves: red left, blue right.
    internal static (byte R, byte G, byte B) SplitColors(int x, int y, int width) => x < width / 2 ? ((byte)220, (byte)40, (byte)40) : ((byte)40, (byte)60, (byte)220);

    // Seeds the photo chat of Mia, pairs, opens the main window and then her chat.
    private async Task OpenMediaChatAsync()
    {
        Server.Phone.Chats.AddPhotoChat();
        await OpenMainAsync();
        App.Find("Row.c-media").Patterns.SelectionItem.Pattern.Select();
        App.Find("Chat.Draft");
        App.WaitForWindow(AppInfo.WindowTitle, AppDriver.DefaultTimeout).SetForeground();
    }

    // A strip over the message box meets it: the bottom of the strip is the top of the box.
    private void AssertJoinedToDraft(string automationId)
    {
        AutomationElement part  = App.Find(automationId);
        AutomationElement draft = App.Find("Chat.Draft");
        Wait.Until(() => Math.Abs(part.BoundingRectangle.Bottom - draft.BoundingRectangle.Top) <= 1, AppDriver.DefaultTimeout,
            () => $"{automationId} ends at y {part.BoundingRectangle.Bottom}, the message box starts at y {draft.BoundingRectangle.Top}.");
    }

    private AutomationElement? FirstPhoto() =>
        App.TryFind("Chat.Messages") is { } list
            ? AppDriver.Search(list, e => e.Properties.AutomationId.ValueOrDefault?.StartsWith("Bubble.Photo.", StringComparison.Ordinal) == true)
            : null;

    // The newest photo that is not the seeded one, which is a sent photo.
    private AutomationElement? SentPhoto(string seeded) =>
        App.TryFind("Chat.Messages") is { } list
            ? AppDriver.Search(list, e => e.Properties.AutomationId.ValueOrDefault is { } id && id.StartsWith("Bubble.Photo.", StringComparison.Ordinal) && id != seeded)
            : null;

    // The load state of the photo is its item status under the test hooks.
    private static void WaitForStatus(AutomationElement photo, string status) =>
        Wait.Until(() => photo.Properties.ItemStatus.ValueOrDefault == status, AppDriver.DefaultTimeout,
            () => $"The photo stayed '{photo.Properties.ItemStatus.ValueOrDefault}', not '{status}'.");

    private static bool HasText(AutomationElement root, string text) => AppDriver.Search(root, e => AppDriver.SafeName(e) == text) is not null;

    // The screen pixel in the middle of an element, after the fade of the element ends.
    private System.Drawing.Color CenterPixel(AutomationElement element)
    {
        App.WaitForWindow(AppInfo.WindowTitle, AppDriver.DefaultTimeout).SetForeground();
        Thread.Sleep(500);
        System.Drawing.Rectangle box = element.BoundingRectangle;
        return PixelAt(box.X + (box.Width / 2), box.Y + (box.Height / 2));
    }

    /// <summary>
    /// Makes a PNG of the given size, 8-bit RGB stored with zlib. A function sets the color of each pixel.
    /// </summary>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="color">Gives the color of a pixel from its x, its y and the width.</param>
    /// <returns>The bytes of the PNG file.</returns>
    internal static byte[] Png(int width, int height, Func<int, int, int, (byte R, byte G, byte B)> color)
    {
        // Each row is one filter byte, set to None, and then the RGB bytes.
        byte[] raw = new byte[height * ((width * 3) + 1)];
        for (int y = 0, at = 0; y < height; y++)
        {
            raw[at++] = 0;
            for (int x = 0; x < width; x++)
            {
                (byte r, byte g, byte b) = color(x, y, width);
                raw[at++] = r;
                raw[at++] = g;
                raw[at++] = b;
            }
        }

        using var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        byte[] header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", data.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();

        static void Chunk(Stream png, string type, byte[] body)
        {
            byte[] length = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, body.Length);
            byte[] typed = [.. System.Text.Encoding.ASCII.GetBytes(type), .. body];
            byte[] crc   = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(typed));
            png.Write(length);
            png.Write(typed);
            png.Write(crc);
        }

        static uint Crc32(byte[] bytes)
        {
            uint crc = 0xFFFFFFFF;
            foreach (byte b in bytes)
            {
                crc ^= b;
                for (int k = 0; k < 8; k++)
                {
                    crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
                }
            }

            return ~crc;
        }
    }

    /// <summary>
    /// Makes a looping 480 x 480 GIF of about 5 MB, with 40 equal frames of red and blue stripes, 8 rows each. Each
    /// frame lasts 100 ms. A strong blur turns the stripes purple, so a pixel tells the sharp GIF from its blurred look.
    /// </summary>
    /// <remarks>
    /// The LZW data sends a clear code before every 2 pixels, so every code stays 3 bits wide and no table is needed.
    /// </remarks>
    /// <returns>The bytes of the GIF file.</returns>
    private static byte[] StripedGif()
    {
        const int Side   = 480;
        const int Frames = 40;

        using var gif = new MemoryStream();
        gif.Write("GIF89a"u8);
        Short(gif, Side);
        Short(gif, Side);

        // A global table of 4 colors. Index 0 is red and index 1 is blue.
        gif.Write([0x91, 0, 0, 220, 30, 30, 30, 30, 220, 0, 0, 0, 0, 0, 0]);
        gif.Write([0x21, 0xFF, 0x0B, .. "NETSCAPE2.0"u8, 0x03, 0x01, 0x00, 0x00, 0x00]);

        // The codes: clear is 4, end is 5, and a pixel is its index. All codes are 3 bits.
        var codes = new List<int>();
        for (int i = 0; i < Side * Side; i += 2)
        {
            codes.AddRange([4, i / Side / 8 % 2, (i + 1) / Side / 8 % 2]);
        }

        codes.Add(5);
        var data = new List<byte>();
        int bits = 0, count = 0;
        foreach (int code in codes)
        {
            bits  |= code << count;
            count += 3;
            while (count >= 8)
            {
                data.Add((byte)bits);
                bits  >>= 8;
                count  -= 8;
            }
        }

        if (count > 0)
        {
            data.Add((byte)bits);
        }

        for (int frame = 0; frame < Frames; frame++)
        {
            gif.Write([0x21, 0xF9, 0x04, 0x04, 10, 0, 0, 0]);
            gif.Write([0x2C, 0, 0, 0, 0]);
            Short(gif, Side);
            Short(gif, Side);
            gif.Write([0x00, 0x02]);
            foreach (byte[] block in data.Chunk(255))
            {
                gif.WriteByte((byte)block.Length);
                gif.Write(block);
            }

            gif.WriteByte(0);
        }

        gif.WriteByte(0x3B);
        return gif.ToArray();

        static void Short(Stream s, int value)
        {
            s.WriteByte((byte)value);
            s.WriteByte((byte)(value >> 8));
        }
    }
}

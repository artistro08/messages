using GMessages.Presentation.Shortcuts;
using Windows.System;

namespace GMessages.Presentation.Tests.Shortcuts;

/// <summary>
/// Checks <see cref="ShortcutMap"/> key-to-command mapping and the help rows.
/// </summary>
[TestClass]
public sealed class ShortcutMapTests
{
    [TestMethod]
    [DataRow(VirtualKey.K, true, false, ShortcutCommand.StartChat)]
    [DataRow(VirtualKey.K, true, true, ShortcutCommand.FocusConversationList)]
    [DataRow(VirtualKey.R, false, false, ShortcutCommand.FocusMessageBox)]
    [DataRow(VirtualKey.E, true, true, ShortcutCommand.ToggleEmoji)]
    [DataRow(VirtualKey.J, true, false, ShortcutCommand.FocusMessages)]
    [DataRow(VirtualKey.Escape, false, false, ShortcutCommand.ExitConversation)]
    [DataRow((VirtualKey)190, true, false, ShortcutCommand.NextConversation)]
    [DataRow((VirtualKey)188, true, true, ShortcutCommand.PreviousConversation)]
    [DataRow((VirtualKey)188, true, false, ShortcutCommand.OpenSettings)]
    [DataRow(VirtualKey.S, true, false, ShortcutCommand.ToggleSidebar)]
    [DataRow((VirtualKey)191, true, true, ShortcutCommand.ShowHelp)]
    [DataRow((VirtualKey)191, true, false, ShortcutCommand.ShowHelp)]
    [DataRow((VirtualKey)187, false, true, ShortcutCommand.OpenReactions)]
    [DataRow(VirtualKey.Enter, true, false, ShortcutCommand.ReplyToMessage)]
    [DataRow(VirtualKey.D, true, false, ShortcutCommand.DeleteConversation)]
    [DataRow(VirtualKey.O, true, true, ShortcutCommand.ShowDetails)]
    [DataRow(VirtualKey.A, true, true, ShortcutCommand.AttachFiles)]
    [DataRow(VirtualKey.P, true, true, ShortcutCommand.AttachPhotos)]
    public void Resolve_MapsKey(VirtualKey key, bool ctrl, bool shift, ShortcutCommand expected)
    {
        Assert.AreEqual(expected, ShortcutMap.Resolve(key, ctrl, shift, false, false, false));
    }

    [TestMethod]
    public void R_InTextBox_IsNull() => Assert.IsNull(ShortcutMap.Resolve(VirtualKey.R, false, false, false, true, false));

    [TestMethod]
    public void ShiftPlus_InTextBox_IsNull() => Assert.IsNull(ShortcutMap.Resolve((VirtualKey)187, false, true, false, true, false));

    [TestMethod]
    public void CtrlEnter_InTextBox_IsNull() => Assert.IsNull(ShortcutMap.Resolve(VirtualKey.Enter, true, false, false, true, false));

    [TestMethod]
    public void CtrlK_InTextBox_StillStartsChat() =>
        Assert.AreEqual(ShortcutCommand.StartChat, ShortcutMap.Resolve(VirtualKey.K, true, false, false, true, false));

    [TestMethod]
    public void Escape_InTextBox_StillExits() =>
        Assert.AreEqual(ShortcutCommand.ExitConversation, ShortcutMap.Resolve(VirtualKey.Escape, false, false, false, true, false));

    /// <summary>
    /// The conversation shortcuts work while typing too. Ctrl + Alt + h is the only Alt chord.
    /// </summary>
    [TestMethod]
    [DataRow(VirtualKey.D, true, false, false, ShortcutCommand.DeleteConversation)]
    [DataRow(VirtualKey.H, true, false, true, ShortcutCommand.ArchiveConversation)]
    [DataRow(VirtualKey.O, true, true, false, ShortcutCommand.ShowDetails)]
    public void ConversationShortcuts_IgnoreTextFocus(VirtualKey key, bool ctrl, bool shift, bool alt, ShortcutCommand expected)
    {
        Assert.AreEqual(expected, ShortcutMap.Resolve(key, ctrl, shift, alt, false, false));
        Assert.AreEqual(expected, ShortcutMap.Resolve(key, ctrl, shift, alt, true, false));
    }

    // A drag over the bubbles leaves the focus in the message box, so Ctrl + c also resolves there. See issue #86.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CtrlC_CopiesSelection_AlsoWhileTyping(bool focusInTextBox) =>
        Assert.AreEqual(ShortcutCommand.CopySelection, ShortcutMap.Resolve(VirtualKey.C, true, false, false, focusInTextBox, false));

    [TestMethod]
    public void CtrlAltK_IsNotAShortcut() => Assert.IsNull(ShortcutMap.Resolve(VirtualKey.K, true, false, true, false, false));

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    public void AltH_WithoutExactlyCtrl_IsNull(bool ctrl, bool shift) => Assert.IsNull(ShortcutMap.Resolve(VirtualKey.H, ctrl, shift, true, false, false));

    // AltGr is Left Ctrl plus Right Alt. With Right Alt down, the app leaves the key to the keyboard layout.
    // Ruling R5-7 sets this rule.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CtrlRightAltH_IsNull(bool focusInTextBox) => Assert.IsNull(ShortcutMap.Resolve(VirtualKey.H, true, false, true, focusInTextBox, true));

    [TestMethod]
    public void CtrlH_WithoutAlt_IsNull() => Assert.IsNull(ShortcutMap.Resolve(VirtualKey.H, true, false, false, false, false));

    [TestMethod]
    public void Unmapped_IsNull() => Assert.IsNull(ShortcutMap.Resolve(VirtualKey.Y, true, false, false, false, false));

    [TestMethod]
    public void CtrlShiftZ_UndoesArchive_NotWhileTyping()
    {
        Assert.AreEqual(ShortcutCommand.UndoArchive, ShortcutMap.Resolve(VirtualKey.Z, true, true, false, false, false));
        Assert.IsNull(ShortcutMap.Resolve(VirtualKey.Z, true, true, false, true, false));
        Assert.IsNull(ShortcutMap.Resolve(VirtualKey.Z, true, false, false, false, false), "Ctrl + z alone no longer undoes an archive.");
    }

    [TestMethod]
    [DataRow(VirtualKey.Number1, ShortcutCommand.OpenConversation1)]
    [DataRow(VirtualKey.Number5, ShortcutCommand.OpenConversation5)]
    [DataRow(VirtualKey.Number9, ShortcutCommand.OpenConversation9)]
    [DataRow(VirtualKey.NumberPad1, ShortcutCommand.OpenConversation1)]
    [DataRow(VirtualKey.NumberPad9, ShortcutCommand.OpenConversation9)]
    public void CtrlNumber_OpensConversationByPlace_AlsoWhileTyping(VirtualKey key, ShortcutCommand expected)
    {
        Assert.AreEqual(expected, ShortcutMap.Resolve(key, true, false, false, false, false));
        Assert.AreEqual(expected, ShortcutMap.Resolve(key, true, false, false, true, false));
        Assert.IsNull(ShortcutMap.Resolve(key, false, false, false, false, false), "A bare number is not a shortcut.");
        Assert.IsNull(ShortcutMap.Resolve(key, true, true, false, false, false), "Ctrl + Shift + number is not a shortcut.");
        Assert.IsNull(ShortcutMap.Resolve(key, true, false, true, false, false), "Ctrl + Alt + number is not a shortcut.");
    }

    // ShortcutMap and ChatsView do math on these members, so they must stay in order with no member between them.
    [TestMethod]
    public void OpenConversationCommands_AreInOrder()
    {
        for (int i = 0; i < 9; i++)
        {
            ShortcutCommand expected = ShortcutCommand.OpenConversation1 + i;
            Assert.AreEqual($"OpenConversation{i + 1}", expected.ToString());
            Assert.AreEqual(expected, ShortcutMap.Resolve(VirtualKey.Number1 + i, true, false, false, false, false));
            Assert.AreEqual(expected, ShortcutMap.Resolve(VirtualKey.NumberPad1 + i, true, false, false, false, false));
        }
    }

    [TestMethod]
    public void CtrlZero_IsNull() => Assert.IsNull(ShortcutMap.Resolve(VirtualKey.Number0, true, false, false, false, false));

    [TestMethod]
    public void HelpRows_AreVerbatimSpecText()
    {
        (string, string)[] expected =
        [
            ("Ctrl + k", "Start new conversation"),
            ("Ctrl + Shift + k", "Focus on conversation list"),
            ("r", "Focus on message box"),
            ("Ctrl + Shift + a", "Attach files"),
            ("Ctrl + Shift + e", "Show/hide emoji picker"),
            ("Ctrl + Shift + p", "Show/hide photos picker"),
            ("Shift + +", "Open reactions selector"),
            ("Ctrl + j", "Focus on messages in conversation"),
            ("Escape", "Exit current conversation"),
            ("Ctrl + .", "Next conversation"),
            ("Ctrl + Shift + ,", "Previous conversation"),
            ("Ctrl + d", "Delete conversation"),
            ("Ctrl + Alt + h", "Archive conversation"),
            ("Ctrl + ,", "Open Settings"),
            ("Ctrl + s", "Show/hide sidebar"),
            ("Ctrl + Shift + o", "Show Details"),
            ("Ctrl + Enter", "Reply to message"),
            ("Ctrl + ?", "Open keyboard shortcut help"),
            ("Ctrl + Shift + z", "Undo archive"),
            ("Ctrl + 1 to 9", "Open conversation by its place in the list"),
        ];

        Assert.HasCount(20, expected);
        CollectionAssert.AreEqual(expected, ShortcutMap.HelpRows.ToArray());
    }
}

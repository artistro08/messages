using System.Collections.ObjectModel;
using System.ComponentModel;
using GMessages.Presentation.Messaging;
using GMessages.Protocol.Proto;

namespace GMessages.Presentation.Main;

/// <summary>
/// Shows the conversations of 1 folder, pinned first and then newest first. Live updates keep the list current.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ChatStore"/> raises its events on the UI thread, so the rows change on the UI thread. The store lives
/// longer than the window, and the list listens to its events. Call <see cref="Dispose"/> when the window closes.
/// </para>
/// <para>
/// With <see cref="PinnedApart"/> on, <see cref="Pinned"/> holds the pinned conversations for the grid of the inbox,
/// and <see cref="Rows"/> holds the others. A row moves between the 2 when the phone pins or unpins it.
/// </para>
/// <para>
/// The folder of a conversation follows its status. The inbox shows the active conversations, except an empty
/// one-on-one chat. Spam and blocked shows the spam and blocked folders. Archived shows the archived and kept-archived
/// conversations. A live update that moves a conversation out of the folder removes its row.
/// </para>
/// </remarks>
public sealed class ConversationListViewModel : INotifyPropertyChanged, IDisposable
{
    // While the pinned grid shows cards, this clock makes the "4 min" times of the cards current each minute.
    private static readonly TimeSpan CardClockTick = TimeSpan.FromMinutes(1);

    private readonly ChatStore _store;
    private readonly ConversationFolder _folder;
    private readonly TimeProvider _time;
    private readonly Action<Action> _post;

    // The conversations that the pages listed since the newest page. A page with no new conversation ends the paging.
    // The rows cannot serve here. Live updates also add rows, because the phone pushes the next page too.
    private readonly HashSet<string> _paged = [];

    // The conversations that changed live while a load ran. A fresh page keeps their rows, because the phone made the
    // page before the change.
    private readonly HashSet<string> _changedMidLoad = [];

    // Null means that no more pages are left.
    private Cursor? _next;
    private bool _isLoading;

    // Live changes animate only after the first load ends, with a page or with a failure.
    private bool _hasLoaded;

    // A reload that a caller asks for during a load runs when that load ends.
    private bool _reloadPending;

    private bool _pinnedApart;
    private bool _pinnedCards;
    private ITimer? _cardClock;

    /// <summary>
    /// Creates an empty list and starts to listen to the store.
    /// </summary>
    /// <param name="store">Loads conversations and raises live updates.</param>
    /// <param name="folder">The folder that the list shows.</param>
    /// <param name="time">Gives the current time for the list times.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public ConversationListViewModel(ChatStore store, ConversationFolder folder, TimeProvider time, Action<Action> post)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(post);

        _store  = store;
        _folder = folder;
        _time   = time;
        _post   = post;

        _store.ConversationChanged += OnConversationChanged;
        _store.Resynced            += OnResynced;
        _store.DraftChanged        += OnDraftChanged;

        // A live row during a load ends the empty list, so the ring hides at once.
        Rows.CollectionChanged   += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLoadingFirstPage)));
        Pinned.CollectionChanged += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLoadingFirstPage)));
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Occurs just before the rows change. The argument is true for a live change and false for a load or a page.
    /// </summary>
    /// <remarks>
    /// A live change is a new message that lifts a row, or a conversation that arrives or leaves. The event comes
    /// before the change, so the view can enable or disable the move and add animations first. Only live changes
    /// animate, never the first load, a reload or a page.
    /// </remarks>
    public event EventHandler<bool>? RowsChanging;

    /// <summary>
    /// Occurs when a live new message comes to a pinned tile that shows a card. The view pops the card.
    /// </summary>
    /// <remarks>The event comes after the row moves, so the view finds the tile at its new place.</remarks>
    public event EventHandler<ConversationRowViewModel>? CardMessageArrived;

    /// <summary>
    /// Gets the rows, pinned first and then newest first. With <see cref="PinnedApart"/> on, the pinned rows are in
    /// <see cref="Pinned"/> instead.
    /// </summary>
    public ObservableCollection<ConversationRowViewModel> Rows { get; } = [];

    /// <summary>
    /// Gets the pinned rows, newest first, while <see cref="PinnedApart"/> is on. The collection is empty otherwise.
    /// </summary>
    public ObservableCollection<ConversationRowViewModel> Pinned { get; } = [];

    /// <summary>Gets the rows in the order they show on the screen: <see cref="Pinned"/>, then <see cref="Rows"/>.</summary>
    public IEnumerable<ConversationRowViewModel> InScreenOrder => Pinned.Concat(Rows);

    /// <summary>
    /// Gets or sets whether pinned conversations show in <see cref="Pinned"/> instead of <see cref="Rows"/>.
    /// </summary>
    /// <remarks>A change moves the rows at once, with no animation. Call it on the UI thread.</remarks>
    public bool PinnedApart
    {
        get => _pinnedApart;
        set
        {
            if (_pinnedApart == value)
            {
                return;
            }

            // Place moves rows between the 2 collections, so the loop runs on a copy.
            _pinnedApart                        = value;
            List<ConversationRowViewModel> rows = [.. InScreenOrder];
            foreach (ConversationRowViewModel row in rows)
            {
                Place(row, live: false);
            }

            SetCardClock();
        }
    }

    /// <summary>
    /// Gets or sets whether an unread pinned tile shows a message card instead of a pill. See
    /// <see cref="ConversationRowViewModel.ShowsCard"/>.
    /// </summary>
    /// <remarks>
    /// A change updates the pinned tiles at once. A row gets the value when it moves into <see cref="Pinned"/>. Call it
    /// on the UI thread.
    /// </remarks>
    public bool PinnedCards
    {
        get => _pinnedCards;
        set
        {
            if (_pinnedCards == value)
            {
                return;
            }

            _pinnedCards = value;
            foreach (ConversationRowViewModel row in Pinned)
            {
                row.ShowCards(value);
            }

            SetCardClock();
        }
    }

    // The clock runs only while the grid shows cards.
    private void SetCardClock()
    {
        bool clockNeeded = _pinnedApart && _pinnedCards;
        if (clockNeeded == (_cardClock is not null))
        {
            return;
        }

        _cardClock?.Dispose();
        _cardClock = clockNeeded ? _time.CreateTimer(_ => _post(RefreshCardTimes), null, CardClockTick, CardClockTick) : null;
    }

    // The cards show "4 min", so their times change each minute.
    private void RefreshCardTimes()
    {
        DateTimeOffset now = _time.GetLocalNow();
        foreach (ConversationRowViewModel row in Pinned)
        {
            row.RefreshCardTime(now);
        }
    }

    /// <summary>Gets whether a page is loading.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (_isLoading == value)
            {
                return;
            }

            _isLoading = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLoading)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLoadingFirstPage)));
        }
    }

    /// <summary>
    /// Gets whether a page is loading into an empty list, which shows the loading ring. This occurs on the first load,
    /// or on a reload after a failed load.
    /// </summary>
    /// <remarks>A list with rows keeps them on the screen while it reloads or loads more.</remarks>
    public bool IsLoadingFirstPage => _isLoading && Rows.Count == 0 && Pinned.Count == 0;

    /// <summary>
    /// Gets whether older pages are left to load. The placeholder rows at the end of the list then show.
    /// </summary>
    public bool HasMorePages => _next is not null;

    /// <summary>
    /// Loads the newest page in place of the rows.
    /// </summary>
    /// <remarks>
    /// Call it on the UI thread. An empty list first shows the conversations that the store already has, so the list
    /// never waits on the phone. The store has them when the window opens again. The page then updates those rows in
    /// place and drops the rows that it does not list. A row that got a new message or first showed during the load
    /// stays. A call during a load runs when that load ends. When the load fails, the rows stay as they were. A load
    /// can fail with no connection, no answer or a network error.
    /// </remarks>
    /// <returns>A task that completes when the page is shown.</returns>
    public async Task LoadAsync()
    {
        if (IsLoading)
        {
            _reloadPending = true;
            return;
        }

        if (Rows.Count == 0 && Pinned.Count == 0)
        {
            foreach (ConversationInfo conversation in _store.CachedConversations())
            {
                Apply(conversation, live: false);
            }
        }

        _changedMidLoad.Clear();
        IsLoading = true;
        try
        {
            (IReadOnlyList<ConversationInfo> page, Cursor? next) = await _store.LoadFolderAsync(_folder, null, CancellationToken.None);

            // The rows stay the same objects, so the selection and the scroll position survive the refresh.
            HashSet<string> listed = [.. page.Select(conversation => conversation.Id)];
            HashSet<string> kept   = [.. listed, .. _changedMidLoad];
            DropUnlisted(Pinned, kept);
            DropUnlisted(Rows, kept);

            _paged.Clear();
            _paged.UnionWith(listed);
            foreach (ConversationInfo conversation in page)
            {
                Apply(conversation, live: false);
            }

            SetNext(next);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A reconnect or the next answer of the phone reloads the list.
            _store.LogFailure("load conversations", ex);
        }
        finally
        {
            IsLoading  = false;
            _hasLoaded = true;
        }

        await RunPendingReloadAsync();
    }

    /// <summary>
    /// Loads the next page below the rows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Call it on the UI thread. The call does nothing during a load or when no more pages are left. The view asks only
    /// while the list is at its bottom, and again when each load ends. Live updates can show all rows of a page before
    /// the page arrives. The page then adds nothing below, the list stays at its bottom, and the view asks again.
    /// </para>
    /// <para>
    /// A page with no conversation that the earlier pages did not list ends the paging. Such a page is empty, or the
    /// phone ignored the cursor. Thus the scroll never asks for the same page forever.
    /// </para>
    /// </remarks>
    /// <returns>
    /// A task that completes when the page is shown. Its result is true when a page came. It is false during a load,
    /// when no pages were left or when the page failed.
    /// </returns>
    public async Task<bool> LoadMoreAsync()
    {
        if (IsLoading || _next is null)
        {
            return false;
        }

        // The set must hold the rows from before the page. The load raises live updates that add the rows of the page
        // before the load returns.
        HashSet<string> shown = [.. InScreenOrder.Select(row => row.Id)];

        bool loaded = false;
        IsLoading   = true;
        try
        {
            (IReadOnlyList<ConversationInfo> page, Cursor? next) = await _store.LoadFolderAsync(_folder, _next, CancellationToken.None);

            bool listsNew = false;
            foreach (ConversationInfo conversation in page)
            {
                listsNew |= _paged.Add(conversation.Id);
            }

            foreach (ConversationInfo conversation in page)
            {
                Apply(conversation, live: false);
                if (!shown.Contains(conversation.Id))
                {
                    Find(conversation.Id)?.MarkPaged();
                }
            }

            // The placeholder rows leave only after the rows of the page are in, so the list does not jump up.
            SetNext(listsNew ? next : null);
            loaded = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The next scroll to the end tries again.
            _store.LogFailure("load more conversations", ex);
        }
        finally
        {
            IsLoading = false;
        }

        await RunPendingReloadAsync();
        return loaded;
    }

    private void SetNext(Cursor? next)
    {
        bool hadMorePages = HasMorePages;
        _next             = next;
        if (hadMorePages != HasMorePages)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasMorePages)));
        }
    }

    // A resync or a reload during a load can make the page stale, so the list loads again.
    private async Task RunPendingReloadAsync()
    {
        if (_reloadPending)
        {
            _reloadPending = false;
            await LoadAsync();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _store.ConversationChanged -= OnConversationChanged;
        _store.Resynced            -= OnResynced;
        _store.DraftChanged        -= OnDraftChanged;
        _cardClock?.Dispose();
    }

    // The load of a page raises live updates too. Thus an update does not animate before the first load ends or during
    // a load.
    private void OnConversationChanged(object? sender, ConversationInfo conversation)
    {
        // Only a new message keeps a row that the page does not list. A mark-read keeps no row of a deleted chat.
        if (IsLoading && (Find(conversation.Id) is not { } row || conversation.LastMessageTime > row.LastMessageTime))
        {
            _changedMidLoad.Add(conversation.Id);
        }

        Apply(conversation, live: _hasLoaded && !IsLoading);
    }

    private void OnResynced(object? sender, EventArgs e) => _post(() => _ = LoadAsync());

    // A live change raises RowsChanging first, so the view animates it.
    private void Apply(ConversationInfo conversation, bool live)
    {
        ConversationRowViewModel? existing = Find(conversation.Id);

        if (!BelongsHere(conversation))
        {
            if (existing is not null)
            {
                RowsChanging?.Invoke(this, live);
                ListOf(existing).Remove(existing);
            }

            return;
        }

        DateTimeOffset now = _time.GetLocalNow();
        string draft       = ChatFormat.DraftLine(_store.Draft(conversation.Id), _store.DraftFiles(conversation.Id));

        if (existing is null)
        {
            var row                                             = new ConversationRowViewModel(conversation, now, _store.LiveUnreadTexts(conversation.Id), draft);
            ObservableCollection<ConversationRowViewModel> list = ListFor(row);
            row.ShowCards(_pinnedCards);

            RowsChanging?.Invoke(this, live);
            list.Insert(TargetIndex(list, row, null), row);
            return;
        }

        DateTimeOffset previousTime = existing.LastMessageTime;
        existing.Update(conversation, now, _store.LiveUnreadTexts(conversation.Id), draft);
        Place(existing, live);

        // The time of the newest message tells a new message. The same text again is a new message too.
        if (live && existing.ShowsCard && existing.LastMessageTime > previousTime && Pinned.Contains(existing))
        {
            CardMessageArrived?.Invoke(this, existing);
        }
    }

    // The row shows the draft, or the newest message again, and does not move.
    private void OnDraftChanged(object? sender, string conversationId)
    {
        if (_store.Find(conversationId) is not { } conversation || Find(conversationId) is null)
        {
            return;
        }

        Apply(conversation, live: false);
    }

    // A row moves to the other collection when the phone pins or unpins it, or when PinnedApart changes.
    private void Place(ConversationRowViewModel row, bool live)
    {
        ObservableCollection<ConversationRowViewModel> from = ListOf(row);
        ObservableCollection<ConversationRowViewModel> to   = ListFor(row);
        int index                                           = from.IndexOf(row);

        if (from == to)
        {
            int target = TargetIndex(to, row, row);
            if (target != index)
            {
                RowsChanging?.Invoke(this, live);
                to.Move(index, target);
            }

            return;
        }

        row.ShowCards(_pinnedCards);
        RowsChanging?.Invoke(this, live);
        from.RemoveAt(index);
        to.Insert(TargetIndex(to, row, null), row);
    }

    private void DropUnlisted(ObservableCollection<ConversationRowViewModel> list, HashSet<string> kept)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (!kept.Contains(list[i].Id))
            {
                RowsChanging?.Invoke(this, false);
                list.RemoveAt(i);
            }
        }
    }

    private ObservableCollection<ConversationRowViewModel> ListFor(ConversationRowViewModel row) => _pinnedApart && row.IsPinned ? Pinned : Rows;

    private ObservableCollection<ConversationRowViewModel> ListOf(ConversationRowViewModel row) => Pinned.Contains(row) ? Pinned : Rows;

    private bool BelongsHere(ConversationInfo conversation) => _folder switch
    {
        ConversationFolder.Inbox       => conversation.IsMainView,
        ConversationFolder.Archived    => conversation.Status is ConversationStatus.Archived or ConversationStatus.KeepArchived,
        ConversationFolder.SpamBlocked => conversation.Status is ConversationStatus.SpamFolder or ConversationStatus.BlockedFolder,
        _                              => throw new InvalidOperationException($"Unknown folder {_folder}."),
    };

    private ConversationRowViewModel? Find(string id) => InScreenOrder.FirstOrDefault(row => row.Id == id);

    // A row goes after each row that sorts before it. A row with the same time stays above the new row.
    private static int TargetIndex(ObservableCollection<ConversationRowViewModel> list, ConversationRowViewModel row, ConversationRowViewModel? skip)
    {
        int index = 0;
        foreach (ConversationRowViewModel other in list)
        {
            if (other == skip)
            {
                continue;
            }

            bool sortsBefore = other.IsPinned != row.IsPinned
                ? other.IsPinned
                : other.LastMessageTime >= row.LastMessageTime;

            if (!sortsBefore)
            {
                break;
            }

            index++;
        }

        return index;
    }
}

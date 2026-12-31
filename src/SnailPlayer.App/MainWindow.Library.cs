using System.Collections.ObjectModel;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using SnailPlayer.Core;
using SnailPlayer.Core.Library;
using Windows.Storage.Pickers;
using Windows.System;

namespace SnailPlayer.App;

// The drawer, the library and the queue.
public sealed partial class MainWindow
{
    private const string Favorites = "お気に入り";

    private enum View { Songs, Favorites, Recent, Albums, Playlists }

    private View _view = View.Songs;
    private Row? _group;
    private readonly List<ToggleButton> _viewChips = [];

    // ================================================================ the drawer

    private void OnLibraryPanel(object sender, RoutedEventArgs e) => ToggleDrawer(TabLibrary);
    private void OnQueuePanel(object sender, RoutedEventArgs e) => ToggleDrawer(TabQueue);
    private void OnSoundPanel(object sender, RoutedEventArgs e) => ToggleDrawer(TabSound);
    private void OnCloseDrawer(object sender, RoutedEventArgs e) => CloseDrawer();

    private void ToggleDrawer(SelectorBarItem tab)
    {
        if (Drawer.Visibility == Visibility.Visible && Tabs.SelectedItem == tab) CloseDrawer();
        else OpenDrawer(tab);
    }

    private void OpenDrawer(SelectorBarItem tab)
    {
        if (_mini) ToggleMini();
        if (_clean) SetClean(false);
        Tabs.SelectedItem = tab;
        TopButtons.Visibility = Visibility.Collapsed;
        if (Drawer.Visibility == Visibility.Visible) return;
        Drawer.Translation = new Vector3(60, 0, 0);
        Drawer.Visibility = Visibility.Visible;
        DispatcherQueue.TryEnqueue(() => Drawer.Translation = Vector3.Zero);
        Relayout();
        Wake();
    }

    private void CloseDrawer()
    {
        Drawer.Visibility = Visibility.Collapsed;
        TopButtons.Visibility = Visibility.Visible;
        Relayout();
        PlayButton.Focus(FocusState.Programmatic);
    }

    private void OnTab(SelectorBar sender, SelectorBarSelectionChangedEventArgs e)
    {
        Visibility On(SelectorBarItem t) => sender.SelectedItem == t ? Visibility.Visible : Visibility.Collapsed;
        LibraryPane.Visibility = On(TabLibrary);
        QueuePane.Visibility = On(TabQueue);
        SoundPane.Visibility = On(TabSound);
        SettingsPane.Visibility = On(TabSettings);
        if (sender.SelectedItem == TabQueue) FillQueue();
        if (sender.SelectedItem == TabSettings) FillDevices();
    }

    // ================================================================ the library

    private void SetUpLibrary()
    {
        foreach (var (v, name) in new[] { (View.Songs, "曲"), (View.Favorites, Favorites), (View.Recent, "最近"), (View.Albums, "アルバム"), (View.Playlists, "リスト") })
        {
            var chip = new ToggleButton { Content = name, Tag = v, IsChecked = v == _view, Style = (Style)Application.Current.Resources["ChipToggle"] };
            chip.Click += (_, _) =>
            {
                _view = v;
                _group = null;
                foreach (var c in _viewChips) c.IsChecked = (View)c.Tag == v;
                FillList();
            };
            _viewChips.Add(chip);
            Views.Children.Add(chip);
        }
        FillList();
    }

    private Playlist? FavoriteList => _library.Playlists().FirstOrDefault(p => p.Name == Favorites);

    private IReadOnlyList<Track> GroupTracks(Row g) =>
        g.Album is { } a ? _library.Albums.FirstOrDefault(x => x.Key == a.Key)?.Tracks ?? [] : g.Playlist is { } p ? _library.PlaylistTracks(p.Id) : [];

    private void FillList()
    {
        if (_closing) return;
        var q = Search.Text.Trim();
        var playing = _pb.Current?.Track.Path;
        Row Song(Track t) => Row.Of(t, t.Path == playing);
        GroupHead.Visibility = _group is null || q.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        IEnumerable<Row> rows;
        if (q.Length > 0) rows = _library.Search(q).Select(Song);
        else if (_group is { } g)
        {
            GroupTitle.Text = g.Title;
            rows = GroupTracks(g).Select(Song);
        }
        else rows = _view switch
        {
            View.Favorites => FavoriteList is { } f ? _library.PlaylistTracks(f.Id).Select(Song) : [],
            View.Recent => _library.RecentlyPlayed(60).Select(Song),
            View.Albums => _library.Albums.Select(Row.Of),
            View.Playlists => _library.Playlists().Where(p => p.Name != Favorites).Select(Row.Of),
            _ => _library.Tracks.OrderBy(t => t.DisplayTitle, StringComparer.CurrentCultureIgnoreCase).Select(Song),
        };
        var list = rows.ToList();
        List.ItemsSource = list;
        ListEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListEmpty.Text = q.Length > 0 ? "見つかりませんでした" : _view switch
        {
            View.Favorites => "お気に入りの曲はまだありません",
            View.Recent => "再生履歴はまだありません",
            View.Playlists when _group is null => "曲を右クリックして「リストに追加」から作れます",
            _ => "「設定」で音楽のフォルダを追加してください",
        };
    }

    private void MarkPlaying()
    {
        if (Drawer.Visibility == Visibility.Visible && LibraryPane.Visibility == Visibility.Visible)
        {
            // keep the place in the list
            var scroll = FindScroll(List);
            var at = scroll?.VerticalOffset ?? 0;
            FillList();
            List.UpdateLayout();
            FindScroll(List)?.ChangeView(null, at, null, true);
        }
        else FillList();
    }

    private static ScrollViewer? FindScroll(DependencyObject o)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(o, i);
            if ((c as ScrollViewer ?? FindScroll(c)) is { } s) return s;
        }
        return null;
    }

    private void OnSearch(object sender, TextChangedEventArgs e) => FillList();

    private void OnSearchKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || List.ItemsSource is not List<Row> { Count: > 0 } rows) return;
        PlayRow(rows[0]);
        e.Handled = true;
    }

    private void OnRowClick(object sender, ItemClickEventArgs e) => PlayRow((Row)e.ClickedItem);

    private void PlayRow(Row row)
    {
        if (row.Track is null)
        {
            _group = row;
            FillList();
            return;
        }
        var rows = ((List<Row>)List.ItemsSource).Where(r => r.Track is not null).ToList();
        _pb.PlayTracks([.. rows.Select(r => r.Track!)], Math.Max(0, rows.IndexOf(row)));
    }

    private void OnGroupBack(object sender, RoutedEventArgs e)
    {
        _group = null;
        FillList();
    }

    private void OnGroupPlay(object sender, RoutedEventArgs e)
    {
        if (_group is { } g) _pb.PlayTracks(GroupTracks(g));
    }

    private static Row? RowAt(RightTappedRoutedEventArgs e) => (e.OriginalSource as FrameworkElement)?.DataContext as Row
        ?? ((e.OriginalSource as ListViewItem)?.Content as Row);

    private static MenuFlyoutItem Item(string text, string glyph, Action act)
    {
        var i = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        i.Click += (_, _) => act();
        return i;
    }

    private void OnRowMenu(object sender, RightTappedRoutedEventArgs e)
    {
        if (RowAt(e) is not { } row) return;
        var tracks = row.Track is { } one ? [one] : GroupTracks(row);
        var menu = new MenuFlyout();
        menu.Items.Add(Item("次に再生", "\uE893", () => _pb.Queue.InsertNext(tracks)));
        menu.Items.Add(Item("キューに追加", "\uE710", () => _pb.Queue.Add(tracks)));
        var add = new MenuFlyoutSubItem { Text = "リストに追加", Icon = new FontIcon { Glyph = "\uE8F4" } };
        foreach (var p in _library.Playlists().Where(p => p.Name != Favorites))
            add.Items.Add(Item(p.Name, "\uE8FD", () =>
            {
                _library.AddToPlaylist(p.Id, tracks);
                Say($"「{p.Name}」に追加しました");
                FillList();
            }));
        add.Items.Add(Item("新しいリスト…", "\uE710", async () =>
        {
            if (await AskAsync("新しいリスト", "", "作る") is not { } name) return;
            if (name == Favorites)
            {
                Say("その名前は使えません");
                return;
            }
            _library.CreatePlaylist(name, tracks);
            FillList();
        }));
        menu.Items.Add(add);
        if (row.Track is { } t)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            var inList = _group?.Playlist ?? (_view == View.Favorites && Search.Text.Length == 0 ? FavoriteList : null);
            if (inList is { } list)
                menu.Items.Add(Item("このリストから外す", "\uE738", () =>
                {
                    _library.SetPlaylistTracks(list.Id, _library.PlaylistTracks(list.Id).Where(x => x.Id != t.Id));
                    FillList();
                    ShowHeart();
                }));
            menu.Items.Add(Item("フォルダで表示", "\uE8B7", () => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{t.Path}\"")));
        }
        else if (row.Playlist is { } p)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item("名前を変える…", "\uE8AC", async () =>
            {
                if (await AskAsync("リストの名前", p.Name, "変える") is not { } name || name == Favorites) return;
                _library.RenamePlaylist(p.Id, name);
                FillList();
            }));
            menu.Items.Add(Item("リストを削除…", "\uE74D", async () =>
            {
                var d = new ContentDialog
                {
                    XamlRoot = Root.XamlRoot, Title = $"「{p.Name}」を削除しますか？", Content = "曲のファイルは消えません。",
                    PrimaryButtonText = "削除", CloseButtonText = "やめる", DefaultButton = ContentDialogButton.Close,
                };
                if (await d.ShowAsync() != ContentDialogResult.Primary) return;
                _library.DeletePlaylist(p.Id);
                FillList();
            }));
        }
        menu.ShowAt((FrameworkElement)sender, e.GetPosition((UIElement)sender));
    }

    private async Task<string?> AskAsync(string title, string text, string ok)
    {
        var box = new TextBox { Text = text };
        var d = new ContentDialog { XamlRoot = Root.XamlRoot, Title = title, Content = box, PrimaryButtonText = ok, CloseButtonText = "やめる", DefaultButton = ContentDialogButton.Primary };
        return await d.ShowAsync() == ContentDialogResult.Primary && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }

    // ---------------------------------------------------------------- the heart

    private void OnHeart(object sender, RoutedEventArgs e)
    {
        if (_pb.Current?.Track is not { Id: not 0 } t) return;
        var id = FavoriteList?.Id ?? _library.CreatePlaylist(Favorites, []);
        var now = _library.PlaylistTracks(id);
        if (now.Any(x => x.Id == t.Id)) _library.SetPlaylistTracks(id, now.Where(x => x.Id != t.Id));
        else _library.AddToPlaylist(id, [t]);
        ShowHeart();
        if (_view == View.Favorites) FillList();
    }

    private void ShowHeart()
    {
        var on = _pb.Current?.Track is { Id: not 0 } t && FavoriteList is { } f && _library.PlaylistTracks(f.Id).Any(x => x.Id == t.Id);
        HeartIcon.Glyph = on ? "\uEB52" : "\uEB51";
        HeartIcon.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(on ? Windows.UI.Color.FromArgb(255, 0xFF, 0x7A, 0x66) : Microsoft.UI.Colors.White);
    }

    // ================================================================ the queue

    private ObservableCollection<Row> _queueRows = [];

    private void FillQueue()
    {
        if (_closing || QueuePane.Visibility == Visibility.Collapsed) return;
        var q = _pb.Queue;
        _queueRows = new(q.Items.Select((t, i) => Row.Of(t, i == q.CurrentIndex)));
        QueueList.ItemsSource = _queueRows;
        QueueNote.Text = _queueRows.Count == 0 ? "まだ何もありません。ライブラリで曲を右クリックすると追加できます。"
            : $"{_queueRows.Count}曲{(q.Shuffle ? " ・ シャッフル中（順番は毎回変わります）" : " ・ ドラッグで並べ替え")}";
    }

    private void OnQueueClick(object sender, ItemClickEventArgs e)
    {
        var i = _queueRows.IndexOf((Row)e.ClickedItem);
        if (i >= 0) _pb.PlayAt(i);
    }

    private void OnQueueReordered(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        if (e.Items.FirstOrDefault() is not Row row) return;
        var to = _queueRows.IndexOf(row);
        // where it was: the first place the two orders differ from either end
        var items = _pb.Queue.Items;
        if (items.Count != _queueRows.Count || to < 0) return;
        int lo = 0, hi = items.Count - 1;
        while (lo < items.Count && ReferenceEquals(items[lo], _queueRows[lo].Track)) lo++;
        while (hi >= 0 && ReferenceEquals(items[hi], _queueRows[hi].Track)) hi--;
        if (lo >= hi) return;
        _pb.Queue.Move(to == lo ? hi : lo, to);
    }

    private void OnQueueMenu(object sender, RightTappedRoutedEventArgs e)
    {
        if (RowAt(e) is not { } row || _queueRows.IndexOf(row) is var i && i < 0) return;
        var menu = new MenuFlyout();
        if (i != _pb.Queue.CurrentIndex) menu.Items.Add(Item("外す", "\uE738", () => _pb.Queue.RemoveAt(i)));
        else menu.Items.Add(new MenuFlyoutItem { Text = "再生中の曲です", IsEnabled = false });
        menu.ShowAt((FrameworkElement)sender, e.GetPosition((UIElement)sender));
    }

    // ================================================================ folders

    private bool _scanning;

    private async void OnUseMusicFolder(object sender, RoutedEventArgs e) =>
        await AddFolderAsync(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));

    private async void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (await picker.PickSingleFolderAsync() is { } f) await AddFolderAsync(f.Path);
    }

    private async Task AddFolderAsync(string path)
    {
        if (path.Length == 0) return;
        if (!_settings.LibraryFolders.Contains(path, StringComparer.OrdinalIgnoreCase)) _settings.LibraryFolders.Add(path);
        _store.Save(_settings);
        ShowFolders();
        await ScanAsync(quiet: false);
        if (_library.Tracks.Count > 0) OpenDrawer(TabLibrary);
    }

    private async void OnRescan(object sender, RoutedEventArgs e) => await ScanAsync(quiet: false);

    private async Task ScanAsync(bool quiet)
    {
        if (_scanning) return;
        _scanning = true;
        ShowWelcome();
        try
        {
            var progress = new Progress<ScanProgress>(p => ScanNote.Text = $"読み込み中… {p.Done} / {p.Total}");
            await _library.ScanAsync([.. _settings.LibraryFolders], progress);
            if (_closing) return;
            ScanNote.Text = $"{_library.Tracks.Count}曲";
            if (!quiet) Say($"{_library.Tracks.Count}曲を読み込みました");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.Log(e);
            Say("フォルダを読み込めませんでした: " + e.Message);
        }
        finally
        {
            _scanning = false;
            if (!_closing) ShowWelcome();
        }
    }

    private void ShowFolders()
    {
        Folders.Children.Clear();
        foreach (var f in _settings.LibraryFolders)
        {
            var g = new Grid();
            g.Children.Add(new TextBlock { Text = f, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 44, 0) });
            var b = new Button { Style = (Style)Application.Current.Resources["Ghost"], HorizontalAlignment = HorizontalAlignment.Right, Content = new FontIcon { Glyph = "\uE711", FontSize = 11 } };
            ToolTipService.SetToolTip(b, "ライブラリから外す（ファイルは消えません）");
            b.Click += async (_, _) =>
            {
                _settings.LibraryFolders.Remove(f);
                _store.Save(_settings);
                ShowFolders();
                await Task.Run(() => _library.RemoveFolder(f));
            };
            g.Children.Add(b);
            Folders.Children.Add(g);
        }
    }
}

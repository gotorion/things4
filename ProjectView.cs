using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Thing4;

public sealed partial class MainWindow
{
    bool showCounts = true;
    string? activeTag;
    Guid? addingTo, selectedTask;
    readonly Dictionary<Guid, Button> taskButtons = [];
    readonly Dictionary<Guid, ProgressRing> rings = [];

    void OpenTrash(object sender, RoutedEventArgs e) => Nav.SelectedIndex = (int)ListKind.Trash;
    void ToggleCounts(object sender, RoutedEventArgs e)
    {
        showCounts = ((ToggleMenuFlyoutItem)sender).IsChecked;
        Render();
    }

    void ShowAdd(object sender, RoutedEventArgs e) => BeginAdd(null);
    void BeginAdd(Guid? section)
    {
        if (!loaded || busy) return;
        if (!CanAdd) Nav.SelectedIndex = 0;
        addingTo = section;
        var group = vm.Selected?.Groups.FirstOrDefault(g => g.Id == section);
        Input.PlaceholderText = "添加到" + (group?.Name ?? (vm.Current == ListKind.Upcoming ? "明天" : Heading.Text));
        Composer.Visibility = Visibility.Visible;
        Input.Focus(FocusState.Keyboard);
    }

    void ShowSearch(object sender, RoutedEventArgs e)
    {
        if (Search.Visibility == Visibility.Visible) CloseSearch();
        else OpenSearch();
    }
    void OpenSearch()
    {
        Search.Visibility = Visibility.Visible;
        Search.Focus(FocusState.Keyboard);
        Search.SelectAll();
    }
    void CloseSearch()
    {
        Search.Text = "";
        Search.Visibility = Visibility.Collapsed;
        Nav.Focus(FocusState.Keyboard);
    }
    void SearchKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) { e.Handled = true; CloseSearch(); }
    }

    ProgressRing ProgressIcon(TaskList list, int size)
    {
        var ring = new ProgressRing { IsIndeterminate = false, Width = size, Height = size,
            Background = Theme("TextFillColorTertiaryBrush"), Minimum = 0, Maximum = 100 };
        if (size == 18) rings[list.Id] = ring;
        UpdateProgress(list, ring);
        return ring;
    }

    void UpdateProgress(TaskList list, ProgressRing ring)
    {
        var (done, total) = vm.Progress(list);
        ring.Value = total == 0 ? 0 : 100.0 * done / total;
        NameControl(ring, $"完成 {done} / {total}");
    }

    void UpdateHeader(TaskList? list)
    {
        bool project = list?.IsArea == false;
        Group.IsEnabled = project;
        NewSection.Visibility = project ? Visibility.Visible : Visibility.Collapsed;
        Description.Text = list?.Description ?? "";
        Description.Visibility = Description.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Symbol.Visibility = project ? Visibility.Collapsed : Visibility.Visible;
        ProgressHost.Children.Clear();
        if (project) ProgressHost.Children.Add(ProgressIcon(list!, 28));
        foreach (var entry in vm.Lists)
            if (rings.TryGetValue(entry.Id, out var ring)) UpdateProgress(entry, ring);
        var tags = vm.Visible("").SelectMany(t => t.Tags ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!tags.Contains(activeTag ?? "", StringComparer.OrdinalIgnoreCase)) activeTag = null;
        TagBar.Visibility = tags.Count > 0 || project ? Visibility.Visible : Visibility.Collapsed;
        Filters.Children.Clear();
        void FilterButton(string? tag)
        {
            var button = new Button { Content = tag ?? "全部", Style = (Style)Application.Current.Resources[
                string.Equals(tag, activeTag, StringComparison.OrdinalIgnoreCase) ? "AccentButtonStyle" : "SubtleButtonStyle"] };
            button.Click += (_, _) => { activeTag = tag; Render(); };
            Filters.Children.Add(button);
        }
        FilterButton(null);
        foreach (var tag in tags) FilterButton(tag);
    }

    void DrawTasks()
    {
        taskButtons.Clear();
        var items = vm.Visible(Search.Text.Trim(), activeTag).ToList();
        if (vm.Selected is { IsArea: false } project)
        {
            foreach (var task in items.Where(t => t.SectionId == null)) Rows.Children.Add(MakeRow(task));
            foreach (var section in project.Groups)
            {
                var tasks = items.Where(t => t.SectionId == section.Id).ToArray();
                if (tasks.Length == 0 && (activeTag != null || Search.Text.Trim().Length > 0)) continue;
                Rows.Children.Add(SectionHeader(project, section));
                foreach (var task in tasks) Rows.Children.Add(MakeRow(task));
            }
        }
        else foreach (var task in items) Rows.Children.Add(MakeRow(task));
        SelectTask(items.Find(t => t.Id == selectedTask));
    }

    void SelectTask(Todo? task)
    {
        if (selectedTask is {} old && taskButtons.TryGetValue(old, out var last))
            last.ClearValue(Control.BackgroundProperty);
        selectedTask = task?.Id;
        if (task != null && taskButtons.TryGetValue(task.Id, out var selected))
            selected.Background = Theme("SubtleFillColorSecondaryBrush");
        When.IsEnabled = Move.IsEnabled = task is { Done: null, Deleted: false };
    }

    Grid SectionHeader(TaskList project, Section section)
    {
        var row = new Grid { Margin = new Thickness(0, 18, 0, 4), BorderThickness = new Thickness(0,0,0,1),
            BorderBrush = Theme("DividerStrokeColorDefaultBrush") };
        row.Children.Add(new TextBlock { Text = section.Name, FontSize = 17,
            Margin = new Thickness(0,0,48,0), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme("AccentTextFillColorPrimaryBrush") });
        var menu = new MenuFlyout();
        void Entry(string text, RoutedEventHandler action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += action;
            menu.Items.Add(item);
        }
        Entry("添加任务", (_, _) => BeginAdd(section.Id));
        Entry("重命名分组", async (_, _) => await SectionDialog(project, section));
        Entry("删除空分组", async (_, _) => await ChangeList(project with
            { Sections = project.Groups.Where(s => s.Id != section.Id).ToArray() }));
        var more = new Button { HorizontalAlignment = HorizontalAlignment.Right, Flyout = menu,
            Content = new FontIcon { Glyph = "\uE712;", FontSize = 15 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        NameControl(more, section.Name + " 分组选项");
        row.Children.Add(more);
        return row;
    }

    async void AddSection(object sender, RoutedEventArgs e)
    {
        if (vm.Selected is { IsArea: false } project) await SectionDialog(project, null);
    }

    async Task SectionDialog(TaskList project, Section? current)
    {
        var name = new TextBox { Header = "分组名称", Text = current?.Name ?? "", MaxLength = 100 };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = current == null ? "新建分组" : "重命名分组",
            Content = new StackPanel { Children = { name, error } }, PrimaryButtonText = "保存", CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var groups = project.Groups.ToList();
                if (current == null) groups.Add(new Section(Guid.NewGuid(), name.Text.Trim()));
                else groups[groups.IndexOf(current)] = current with { Name = name.Text.Trim() };
                var updated = project with { Sections = groups.ToArray() };
                await vm.SaveListAsync(updated);
                RebuildLists(updated);
            }
            catch (Exception ex) { args.Cancel = true; error.Text = ex.Message; }
            finally { deferral.Complete(); }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && current == null)
            Scroll.ChangeView(null, Scroll.ScrollableHeight, null);
    }

    static ComboBox SectionPicker(ComboBox owner, List<TaskList> choices, Todo task)
    {
        var section = new ComboBox { Header = "分组", HorizontalAlignment = HorizontalAlignment.Stretch };
        void Refresh()
        {
            var list = owner.SelectedIndex > 0 ? choices[owner.SelectedIndex - 1] : null;
            var groups = list?.Groups.ToList() ?? [];
            section.Tag = groups;
            section.ItemsSource = groups.Select(g => g.Name).Prepend("无分组").ToArray();
            section.SelectedIndex = groups.FindIndex(g => g.Id == task.SectionId) + 1;
            section.Visibility = groups.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        owner.SelectionChanged += (_, _) => Refresh();
        Refresh();
        return section;
    }
    static Guid? PickedSection(ComboBox section) => section.SelectedIndex > 0
        ? ((List<Section>)section.Tag)[section.SelectedIndex - 1].Id : null;

    async void MoveTask(object sender, RoutedEventArgs e)
    {
        if (vm.Items.Find(t => t.Id == selectedTask) is not {} task) return;
        var lists = vm.OrderedLists().ToList();
        var owner = new ComboBox { Header = "领域或项目", ItemsSource = lists.Select(vm.PathLabel).Prepend("无归属").ToArray(),
            SelectedIndex = lists.FindIndex(l => l.Id == task.ListId) + 1, HorizontalAlignment = HorizontalAlignment.Stretch };
        var section = SectionPicker(owner, lists, task);
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "移动任务", PrimaryButtonText = "移动",
            CloseButtonText = "取消", Content = new StackPanel { Spacing = 10, Children = { owner, section } } };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await Persist(task.MoveTo(owner.SelectedIndex > 0 ? lists[owner.SelectedIndex - 1].Id : null)
                with { SectionId = PickedSection(section) });
    }

    async void SetDates(object sender, RoutedEventArgs e)
    {
        if (vm.Items.Find(t => t.Id == selectedTask) is not {} task) return;
        var panel = new StackPanel { Spacing = 12 };
        CalendarDatePicker Picker(string header, DateOnly? date)
        {
            var picker = new CalendarDatePicker { Header = header, PlaceholderText = "未设置",
                Date = date is {} d ? new DateTimeOffset(d.ToDateTime(new TimeOnly(12,0))) : null };
            var clear = new Button { Content = "清除", VerticalAlignment = VerticalAlignment.Bottom };
            clear.Click += (_, _) => picker.Date = null;
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { picker, clear } });
            return picker;
        }
        var plan = Picker("计划日期", task.Plan);
        var due = Picker("截止日期", task.Due);
        static DateOnly? Date(CalendarDatePicker p) => p.Date is {} d ? DateOnly.FromDateTime(d.DateTime) : null;
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "安排日期", Content = panel,
            PrimaryButtonText = "保存", SecondaryButtonText = "今天", CloseButtonText = "取消" };
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.None)
            await Persist(task.Schedule(result == ContentDialogResult.Secondary ? vm.Today : Date(plan), Date(due), task.Bucket));
    }
}

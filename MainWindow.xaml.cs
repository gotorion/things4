using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using System.Runtime.InteropServices;

namespace Thing4;

public sealed partial class MainWindow : Window
{
    readonly TasksViewModel vm = new(new TaskStore(Path.Combine(
        Environment.GetEnvironmentVariable("THING4_DATA_DIR") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Thing4", "tasks.db")), TimeProvider.System);
    readonly (string name, string glyph, uint rgb, string empty, string hint)[] pages =
    [
        ("收件箱", "\uE715", 0x3983EB, "收件箱已清空", "按 Ctrl + N，记下脑海中的下一件事"),
        ("今天", "\uE735", 0xEBA519, "今天没有待办", "在这里添加任务，或从收件箱安排到今天"),
        ("即将到来", "\uE787", 0xE06979, "还没有未来安排", "未来的计划和截止日期会显示在这里"),
        ("随时", "\uE8FD", 0x20A695, "没有可行动的任务", "把已整理、随时可以开始的任务放在这里"),
        ("有朝一日", "\uE7B8", 0x9474DB, "暂时没有搁置的任务", "留住以后想做的事"),
        ("日志", "\uE73E", 0x3BA86B, "还没有完成记录", "勾选任务后，回来查看你的进展"),
        ("废纸篓", "\uE74D", 0x8793A5, "废纸篓是空的", "删除的任务可以在这里恢复")
    ];
    readonly List<TextBlock> counts = [];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(30) };
    DateOnly rendered;
    bool loaded, busy, composing;

    static SolidColorBrush Ink(uint rgb) => new(Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    static Brush Theme(string key) => (Brush)Application.Current.Resources[key];
    static void NameControl(FrameworkElement control, string name)
    {
        AutomationProperties.SetName(control, name);
        ToolTipService.SetToolTip(control, name);
    }

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);

    public MainWindow()
    {
        InitializeComponent();
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min((int)(1040 * scale), (int)(area.Width * .9));
        int height = Math.Min((int)(720 * scale), (int)(area.Height * .9));
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2, width, height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min(width, (int)(640 * scale));
            presenter.PreferredMinimumHeight = Math.Min(height, (int)(440 * scale));
        }
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
        }
        else
        {
            AppTitleBar.Visibility = Visibility.Collapsed;
        }
        Root.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 750;
            Side.Width = narrow ? 170 : 222;
            Body.Padding = narrow ? new Thickness(14,20,14,8) : new Thickness(36,28,36,8);
        };
        foreach (var page in pages)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(new FontIcon { Glyph = page.glyph, Foreground = Ink(page.rgb), FontSize = 18 });
            var label = new TextBlock { Text = page.name, FontSize = 15 };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            var count = new TextBlock { Opacity = .65, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            counts.Add(count);
            Grid.SetColumn(count, 2);
            row.Children.Add(count);
            AutomationProperties.SetName(row, page.name);
            if (Nav.Items.Count == (int)ListKind.Trash)
                Nav.Items.Add(new ListViewItem { Content = row, Visibility = Visibility.Collapsed });
            else Nav.Items.Add(row);
        }
        Nav.SelectedIndex = 0;
        Input.TextCompositionStarted += (_, _) => composing = true;
        Input.TextCompositionEnded += (_, _) => composing = false;
        Shortcut(VirtualKey.N, () => BeginAdd(null));
        Shortcut(VirtualKey.F, OpenSearch);
        timer.Tick += (_, _) => RefreshDate();
        Activated += (_, _) => RefreshDate();
        Closed += (_, _) => timer.Stop();
        Root.Loaded += async (_, _) => await LoadTasks();
    }

    void Shortcut(VirtualKey key, Action action)
    {
        var shortcut = new KeyboardAccelerator { Key = key, Modifiers = VirtualKeyModifiers.Control };
        shortcut.Invoked += (_, e) => { if (loaded && !busy) action(); e.Handled = true; };
        Root.KeyboardAccelerators.Add(shortcut);
    }

    async Task LoadTasks()
    {
        Input.IsEnabled = false;
        try
        {
            await vm.LoadAsync();
            loaded = true;
            NewList.IsEnabled = true;
            RebuildLists(null);
            Input.IsEnabled = true;
            Error.IsOpen = false;
            Render();
            timer.Start();
            Nav.Focus(FocusState.Programmatic);
        }
        catch (Exception ex)
        {
            var retry = new Button { Content = "重试" };
            retry.Click += async (_, _) => await LoadTasks();
            Error.ActionButton = retry;
            Error.Message = "读取失败：" + ex.Message;
            Error.IsOpen = true;
        }
    }

    bool CanAdd => vm.Current is not (ListKind.Log or ListKind.Trash);
    void RefreshDate() { if (loaded && !busy && rendered != vm.Today) Render(); }
    void Navigate(object sender, SelectionChangedEventArgs e)
    {
        if (rebuilding) return;
        if (Nav.SelectedIndex < 0) { Nav.SelectedIndex = selectedIndex; return; }
        selectedIndex = Nav.SelectedIndex;
        vm.Selected = (Nav.SelectedItem as Grid)?.Tag as TaskList;
        vm.Current = vm.Selected == null ? (ListKind)selectedIndex : ListKind.Custom;
        activeTag = null;
        selectedTask = null;
        addingTo = null;
        Composer.Visibility = Search.Visibility = Visibility.Collapsed;
        Search.Text = "";
        Scroll.ChangeView(null, 0, null);
        Render();
    }
    void Filter(object sender, TextChangedEventArgs e) => Render();

    void Render()
    {
        if (!loaded) return;
        rendered = vm.Today;
        var list = vm.Selected;
        var page = pages[list == null ? (int)vm.Current : 0];
        Manage.Visibility = list == null ? Visibility.Collapsed : Visibility.Visible;
        Finish.Visibility = list?.IsArea == false ? Visibility.Visible : Visibility.Collapsed;
        if (list != null)
            page = (list.Name, ListGlyph(list), 0x3983EBu, list.IsArea ? "领域里还没有待办" : "项目里还没有待办",
                list.IsArea ? "直接添加任务，或从左下角新建项目" : "点击底部 ＋ 添加项目的下一步行动");
        foreach (var (entry, count) in listCounts)
        {
            int n = vm.Items.Count(t => vm.Contains(entry, t));
            count.Text = showCounts && n > 0 ? n.ToString() : "";
        }
        Heading.Text = page.name;
        UpdateHeader(list);
        Symbol.Glyph = EmptyIcon.Glyph = page.glyph;
        Symbol.Foreground = EmptyIcon.Foreground = Ink(page.rgb);
        for (int i = 0; i < pages.Length; i++)
        {
            var n = vm.Items.Count(t => t.Matches((ListKind)i, rendered));
            if ((ListKind)i == ListKind.Log) n += vm.Lists.Count(l => l.Completed);
            counts[i].Text = !showCounts || n == 0 ? "" : n.ToString();
        }
        Plus.IsEnabled = true;
        Input.PlaceholderText = vm.Current == ListKind.Upcoming ? "添加到明天" : "添加到" + page.name;
        Rows.Children.Clear();
        if (vm.Current == ListKind.Log && activeTag == null)
            foreach (var project in vm.Lists.Where(l => l.Completed &&
                l.Name.Contains(Search.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
                Rows.Children.Add(ProjectHistory(project));
        DrawTasks();
        Empty.Visibility = Rows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var filtering = !string.IsNullOrWhiteSpace(Search.Text);
        EmptyTitle.Text = filtering ? "没有匹配的任务" : page.empty;
        Hint.Text = filtering ? "试试其他标题或备注关键词" : page.hint;
    }

    Grid MakeRow(Todo item)
    {
        var row = new Grid { Padding = new Thickness(0,2,0,2), ColumnSpacing = 6,
            BorderBrush = Theme("DividerStrokeColorDefaultBrush"), BorderThickness = new Thickness(0,0,0,1) };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        if (!item.Deleted)
        {
            var check = new CheckBox { MinWidth = 0, Width = 29, IsChecked = item.Done != null };
            NameControl(check, (item.Done == null ? "完成 " : "恢复 ") + item.Title);
            check.Click += async (_, _) => { if (!await Persist(vm.Toggle(item))) check.IsChecked = item.Done != null; };
            row.Children.Add(check);
        }
        var text = new StackPanel { Spacing = 4 };
        text.Children.Add(new TextBlock { Text = item.Title, FontSize = 16, TextWrapping = TextWrapping.Wrap });
        if (item.Notes.Length > 0) ((TextBlock)text.Children[0]).Text += "  ▤";
        List<string> meta = (item.Tags ?? []).Select(t => "#" + t).ToList();
        if (vm.Find(item.ListId) is {} owner && owner.Id != vm.Selected?.Id)
            meta.Add(vm.PathLabel(owner));
        if (item.Done is {} done) meta.Add($"完成于 {done.ToLocalTime():yyyy-MM-dd HH:mm}");
        else
        {
            if (item.Plan is {} plan) meta.Add(plan == rendered ? "计划今天" : $"计划 {plan:yyyy-MM-dd}");
            if (item.Due is {} due) meta.Add((due < rendered ? "已逾期 " : "截止 ") + due.ToString("yyyy-MM-dd"));
        }
        if (meta.Count > 0) text.Children.Add(new TextBlock { Text = string.Join("    ", meta), FontSize = 12,
            Foreground = item.Due < rendered && item.Done == null ? Theme("SystemFillColorCriticalBrush") : Theme("TextFillColorSecondaryBrush") });
        var edit = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        Grid.SetColumn(edit, 1);
        NameControl(edit, item.Title);
        taskButtons[item.Id] = edit;
        if (selectedTask == item.Id) edit.Background = Theme("SubtleFillColorSecondaryBrush");
        edit.Click += (_, _) => SelectTask(item);
        edit.DoubleTapped += async (_, _) => await Edit(item);
        edit.KeyDown += async (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; await Edit(item); } };
        row.Children.Add(edit);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        void ActionButton(string label, Func<Task> run)
        {
            var button = new Button { Content = label, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
            button.Click += async (_, _) => await run();
            actions.Children.Add(button);
        }
        if (item.Deleted) ActionButton("恢复", () => Persist(item with { Deleted = false }));
        else
        {
            var menu = new MenuFlyout();
            void Option(string name, Func<Task> action)
            {
                var option = new MenuFlyoutItem { Text = name };
                option.Click += async (_, _) => await action();
                menu.Items.Add(option);
            }
            Option("编辑任务", () => Edit(item));
            if (item.Done == null) Option("今天", () => Persist(item.Schedule(vm.Today, item.Due, Bucket.Active)));
            Option("删除", () => Persist(item with { Deleted = true }));
            row.ContextFlyout = menu;
            var more = new Button { Content = new FontIcon { Glyph = "\uE712;", FontSize = 14 },
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"], Flyout = menu };
            NameControl(more, "任务选项");
            actions.Children.Add(more);
        }
        return row;
    }

    async void InputKey(object sender, KeyRoutedEventArgs e)
    {
        if (composing) return;
        if (e.Key == VirtualKey.Escape) { Input.Text = ""; Composer.Visibility = Visibility.Collapsed; Nav.Focus(FocusState.Keyboard); e.Handled = true; }
        if (e.Key == VirtualKey.Enter) { e.Handled = true; await Create(); }
    }
    async void Add(object sender, RoutedEventArgs e) => await Create();
    async Task Create()
    {
        if (!loaded || busy || !CanAdd || string.IsNullOrWhiteSpace(Input.Text)) return;
        var task = new Todo(Guid.NewGuid(), Input.Text.Trim());
        task = vm.Current switch
        {
            ListKind.Custom => task.MoveTo(vm.Selected!.Id),
            ListKind.Today => task.Schedule(vm.Today, null, Bucket.Active),
            ListKind.Upcoming => task.Schedule(vm.Today.AddDays(1), null, Bucket.Active),
            ListKind.Anytime => task with { Bucket = Bucket.Active },
            ListKind.Someday => task with { Bucket = Bucket.Someday },
            _ => task
        };
        task = task with { SectionId = addingTo, Tags = activeTag == null ? null : [activeTag] };
        if (await Persist(task))
        {
            Input.Text = Search.Text = "";
            Composer.Visibility = Visibility.Collapsed;
            if (taskButtons.TryGetValue(task.Id, out var added)) added.StartBringIntoView();
        }
        if (Composer.Visibility == Visibility.Visible) Input.Focus(FocusState.Keyboard);
    }

    async Task<bool> Persist(Todo task)
    {
        if (busy) return false;
        busy = true;
        Root.IsHitTestVisible = false;
        Input.IsReadOnly = true;
        try
        {
            await vm.SaveAsync(task);
            Error.IsOpen = false;
            Render();
            Nav.Focus(FocusState.Programmatic);
            return true;
        }
        catch (Exception ex)
        {
            Error.ActionButton = null;
            Error.Message = "保存失败，请重试：" + ex.Message;
            Error.IsOpen = true;
            return false;
        }
        finally { busy = false; Root.IsHitTestVisible = true; Input.IsReadOnly = false; }
    }

    async Task Edit(Todo task)
    {
        if (busy) return;
        var title = new TextBox { Header = "任务", Text = task.Title };
        var notes = new TextBox { Header = "备注", Text = task.Notes, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, Height = 100 };
        var bucket = new ComboBox { Header = "任务状态", ItemsSource = new[] { "收件箱", "随时", "有朝一日" },
            SelectedIndex = (int)task.Bucket, HorizontalAlignment = HorizontalAlignment.Stretch };
        CalendarDatePicker Picker(string label, DateOnly? date) => new() { Header = label, PlaceholderText = "未设置",
            Date = date is {} d ? new DateTimeOffset(d.ToDateTime(new TimeOnly(12,0))) : null,
            Width = 210 };
        var plan = Picker("计划日期", task.Plan);
        var due = Picker("截止日期", task.Due);
        var choices = vm.OrderedLists().ToList();
        if (vm.Find(task.ListId) is { Completed: true } old) choices.Add(old);
        var owner = new ComboBox { Header = "领域或项目", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = choices.Select(vm.PathLabel).Prepend("无归属").ToArray(),
            SelectedIndex = choices.FindIndex(l => l.Id == task.ListId) + 1 };
        owner.SelectionChanged += (_, _) =>
        {
            if (owner.SelectedIndex > 0 && bucket.SelectedIndex == 0) bucket.SelectedIndex = 1;
        };
        var tags = new TextBox { Header = "标签", PlaceholderText = "用逗号分隔多个标签", Text = string.Join("，", task.Tags ?? []) };
        var section = SectionPicker(owner, choices, task);
        var panel = new StackPanel { Width = 340, Spacing = 10, Children = { title, notes, tags, owner, section, bucket } };
        foreach (var picker in new[] { plan, due })
        {
            var clear = new Button { Content = "清除", VerticalAlignment = VerticalAlignment.Bottom };
            clear.Click += (_, _) => picker.Date = null;
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { picker, clear } });
        }
        plan.DateChanged += (_, _) => { if (plan.Date != null) bucket.SelectedIndex = 1; };
        due.DateChanged += (_, _) => { if (due.Date != null && bucket.SelectedIndex == 0) bucket.SelectedIndex = 1; };
        bucket.SelectionChanged += (_, _) =>
        {
            if (bucket.SelectedIndex != 1) plan.Date = null;
            if (bucket.SelectedIndex == 0) { due.Date = null; owner.SelectedIndex = 0; }
        };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Theme("SystemFillColorCriticalBrush") };
        panel.Children.Add(message);
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "编辑任务", Content = panel,
            PrimaryButtonText = "保存", CloseButtonText = "取消" };
        static DateOnly? ReadDate(CalendarDatePicker p) => p.Date is {} d ? DateOnly.FromDateTime(d.DateTime) : null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                args.Cancel = true;
                if (string.IsNullOrWhiteSpace(title.Text)) { message.Text = "请输入任务名称"; return; }
                var updated = task.Schedule(ReadDate(plan), ReadDate(due), (Bucket)bucket.SelectedIndex)
                    with { Title = title.Text.Trim(), Notes = notes.Text.Trim() };
                updated = updated.MoveTo(owner.SelectedIndex > 0 ? choices[owner.SelectedIndex - 1].Id : null);
                args.Cancel = !await Persist(updated with { Tags = Todo.ParseTags(tags.Text), SectionId = PickedSection(section) });
                if (args.Cancel) message.Text = Error.Message;
            }
            finally { deferral.Complete(); }
        };
        await dialog.ShowAsync();
    }
}

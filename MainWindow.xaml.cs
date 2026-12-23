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
            Body.Padding = narrow ? new Thickness(14,24,14,12) : new Thickness(44,42,44,20);
            Search.Visibility = e.NewSize.Width < 590 ? Visibility.Collapsed : Visibility.Visible;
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
            Nav.Items.Add(row);
        }
        Nav.SelectedIndex = 0;
        Input.TextCompositionStarted += (_, _) => composing = true;
        Input.TextCompositionEnded += (_, _) => composing = false;
        Shortcut(VirtualKey.N, () => {
            if (!CanAdd) Nav.SelectedIndex = 0;
            Input.Focus(FocusState.Keyboard);
        });
        Shortcut(VirtualKey.F, () => { Search.Focus(FocusState.Keyboard); Search.SelectAll(); });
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
            Input.IsEnabled = true;
            Error.IsOpen = false;
            Render();
            timer.Start();
            Input.Focus(FocusState.Programmatic);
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
        if (Nav.SelectedIndex < 0) { Nav.SelectedIndex = (int)vm.Current; return; }
        vm.Current = (ListKind)Nav.SelectedIndex;
        Search.Text = "";
        Scroll.ChangeView(null, 0, null);
        Render();
    }
    void Filter(object sender, TextChangedEventArgs e) => Render();

    void Render()
    {
        if (!loaded) return;
        rendered = vm.Today;
        var page = pages[(int)vm.Current];
        Heading.Text = page.name;
        DateLabel.Text = rendered.ToString("M月d日  dddd", new System.Globalization.CultureInfo("zh-CN"));
        Symbol.Glyph = EmptyIcon.Glyph = page.glyph;
        Symbol.Foreground = EmptyIcon.Foreground = Ink(page.rgb);
        for (int i = 0; i < pages.Length; i++)
        {
            var n = vm.Items.Count(t => t.Matches((ListKind)i, rendered));
            counts[i].Text = n == 0 ? "" : n.ToString();
        }
        Composer.Visibility = CanAdd ? Visibility.Visible : Visibility.Collapsed;
        Input.PlaceholderText = vm.Current == ListKind.Upcoming ? "添加到明天" : "添加到" + page.name;
        Rows.Children.Clear();
        foreach (var item in vm.Visible(Search.Text.Trim())) Rows.Children.Add(MakeRow(item));
        Empty.Visibility = Rows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var filtering = !string.IsNullOrWhiteSpace(Search.Text);
        EmptyTitle.Text = filtering ? "没有匹配的任务" : page.empty;
        Hint.Text = filtering ? "试试其他标题或备注关键词" : page.hint;
        Footer.Text = $"{Rows.Children.Count} 项     ·     Ctrl + N  新建     ·     Ctrl + F  搜索";
    }

    Grid MakeRow(Todo item)
    {
        var row = new Grid { Padding = new Thickness(0,9,0,9), ColumnSpacing = 6,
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
        if (item.Notes.Length > 0) text.Children.Add(new TextBlock { Text = item.Notes, Opacity = .7,
            TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        List<string> meta = [];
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
        edit.Click += async (_, _) => await Edit(item);
        row.Children.Add(edit);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        void ActionButton(string label, Func<Task> run)
        {
            var button = new Button { Content = label, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
            if (label == "删除")
            {
                button.Content = new FontIcon { Glyph = "\uE74D", FontSize = 15, Opacity = .7 };
                NameControl(button, label);
            }
            if (label == "今天") button.Foreground = Theme("AccentTextFillColorPrimaryBrush");
            button.Click += async (_, _) => await run();
            actions.Children.Add(button);
        }
        if (item.Deleted) ActionButton("恢复", () => Persist(item with { Deleted = false }));
        else
        {
            if (item.Done == null && item.Plan != rendered)
                ActionButton("今天", () => Persist(item.Schedule(vm.Today, item.Due, Bucket.Active)));
            ActionButton("编辑", () => Edit(item));
            ActionButton("删除", () => Persist(item with { Deleted = true }));
        }
        return row;
    }

    async void InputKey(object sender, KeyRoutedEventArgs e)
    {
        if (composing) return;
        if (e.Key == VirtualKey.Escape) { Input.Text = ""; e.Handled = true; }
        if (e.Key == VirtualKey.Enter) { e.Handled = true; await Create(); }
    }
    async void Add(object sender, RoutedEventArgs e) => await Create();
    async Task Create()
    {
        if (!loaded || busy || !CanAdd || string.IsNullOrWhiteSpace(Input.Text)) return;
        var task = new Todo(Guid.NewGuid(), Input.Text.Trim());
        task = vm.Current switch
        {
            ListKind.Today => task.Schedule(vm.Today, null, Bucket.Active),
            ListKind.Upcoming => task.Schedule(vm.Today.AddDays(1), null, Bucket.Active),
            ListKind.Anytime => task with { Bucket = Bucket.Active },
            ListKind.Someday => task with { Bucket = Bucket.Someday },
            _ => task
        };
        if (await Persist(task))
        {
            Input.Text = Search.Text = "";
            Scroll.ChangeView(null, 0, null);
        }
        Input.Focus(FocusState.Keyboard);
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
            if (CanAdd) Input.Focus(FocusState.Programmatic);
            else Nav.Focus(FocusState.Programmatic);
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
        var bucket = new ComboBox { Header = "归属", ItemsSource = new[] { "收件箱", "随时", "有朝一日" },
            SelectedIndex = (int)task.Bucket, HorizontalAlignment = HorizontalAlignment.Stretch };
        CalendarDatePicker Picker(string label, DateOnly? date) => new() { Header = label, PlaceholderText = "未设置",
            Date = date is {} d ? new DateTimeOffset(d.ToDateTime(new TimeOnly(12,0))) : null,
            Width = 210 };
        var plan = Picker("计划日期", task.Plan);
        var due = Picker("截止日期", task.Due);
        var panel = new StackPanel { Width = 340, Spacing = 12, Children = { title, notes, bucket } };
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
            if (bucket.SelectedIndex == 0) due.Date = null;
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
                args.Cancel = !await Persist(updated);
                if (args.Cancel) message.Text = Error.Message;
            }
            finally { deferral.Complete(); }
        };
        await dialog.ShowAsync();
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace Thing4;

public sealed partial class MainWindow
{
    readonly Dictionary<TaskList, TextBlock> listCounts = [];
    bool rebuilding;
    int selectedIndex;
    static string ListGlyph(TaskList list) => list.IsArea ? "\uE8B7" : "\uEA3A";

    void RebuildLists(TaskList? select, ListKind fallback = ListKind.Inbox)
    {
        rebuilding = true;
        int target = (int)fallback;
        while (Nav.Items.Count > pages.Length) Nav.Items.RemoveAt(Nav.Items.Count - 1);
        listCounts.Clear();
        rings.Clear();
        foreach (var list in vm.OrderedLists())
        {
            var row = new Grid { Tag = list, ColumnSpacing = 9,
                Margin = new Thickness(list.AreaId == null ? 0 : 18, 0, 0, 0),
                Padding = new Thickness(0, list.IsArea || listCounts.Count == 0 ? 12 : 0, 0, 0) };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(list.IsArea ? new FontIcon { Glyph = ListGlyph(list), FontSize = 17,
                Foreground = Theme(list.IsArea ? "TextFillColorSecondaryBrush" : "AccentTextFillColorPrimaryBrush") } : ProgressIcon(list, 18));
            var name = new TextBlock { Text = list.Name, TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = list.IsArea ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            var count = new TextBlock { FontSize = 13, Opacity = .65 };
            Grid.SetColumn(count, 2);
            row.Children.Add(count);
            listCounts.Add(list, count);
            NameControl(row, vm.PathLabel(list));
            if (list.Id == select?.Id) target = Nav.Items.Count;
            Nav.Items.Add(row);
        }
        rebuilding = false;
        Nav.SelectedIndex = target;
        Nav.ScrollIntoView(Nav.SelectedItem);
        Render();
    }

    async void NewArea(object sender, RoutedEventArgs e) => await ListDialog(true);
    async void NewProject(object sender, RoutedEventArgs e) => await ListDialog(false);
    async void EditList(object sender, RoutedEventArgs e)
    {
        if (vm.Selected is {} list) await ListDialog(list.IsArea, list);
    }

    async Task ListDialog(bool area, TaskList? existing = null)
    {
        if (busy) return;
        string kind = area ? "领域" : "项目";
        var title = new TextBox { Header = kind + "名称", Text = existing?.Name ?? "",
            PlaceholderText = area ? "例如：家庭、工作" : "例如：规划春季旅行", MaxLength = 100 };
        var areas = vm.Lists.Where(l => l.IsArea).ToList();
        var parentId = existing != null ? existing.AreaId :
            vm.Selected?.IsArea == true ? vm.Selected.Id : vm.Selected?.AreaId;
        var parent = new ComboBox { Header = "所属领域", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = areas.Select(l => l.Name).Prepend("独立项目").ToArray(),
            SelectedIndex = areas.FindIndex(l => l.Id == parentId) + 1 };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Theme("SystemFillColorCriticalBrush") };
        var panel = new StackPanel { Width = 320, Spacing = 14, Children = { title } };
        var description = new TextBox { Header = "项目说明", AcceptsReturn = true, Height = 90,
            TextWrapping = TextWrapping.Wrap, Text = existing?.Description ?? "" };
        if (!area) { panel.Children.Add(parent); panel.Children.Add(description); }
        panel.Children.Add(message);
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = (existing == null ? "新建" : "编辑") + kind,
            Content = panel, DefaultButton = ContentDialogButton.Primary,
            PrimaryButtonText = existing == null ? "创建" : "保存", CloseButtonText = "取消" };
        dialog.Opened += (_, _) => { title.Focus(FocusState.Programmatic); title.SelectAll(); };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            busy = true;
            try
            {
                var list = new TaskList(existing?.Id ?? Guid.NewGuid(), title.Text.Trim(), area,
                    !area && parent.SelectedIndex > 0 ? areas[parent.SelectedIndex - 1].Id : null,
                    Description: description.Text.Trim(), Sections: existing?.Sections);
                await vm.SaveListAsync(list);
                Error.IsOpen = false;
                RebuildLists(list);
            }
            catch (Exception ex) { message.Text = ex.Message; args.Cancel = true; }
            finally { busy = false; deferral.Complete(); }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) Nav.Focus(FocusState.Programmatic);
    }

    async void RemoveList(object sender, RoutedEventArgs e)
    {
        if (vm.Selected is not {} list) return;
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = $"删除「{list.Name}」？",
            Content = "仅可删除空列表。此操作无法撤销。", PrimaryButtonText = "删除", CloseButtonText = "取消" };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await ChangeList(list, true);
    }

    async void CompleteProject(object sender, RoutedEventArgs e)
    {
        if (vm.Selected is { IsArea: false } project) await ChangeList(project with { Completed = true });
    }

    async Task ChangeList(TaskList list, bool remove = false)
    {
        if (busy) return;
        busy = true;
        try
        {
            await vm.SaveListAsync(list, remove);
            Error.IsOpen = false;
            RebuildLists(remove || list.Completed ? null : list, list.Completed ? ListKind.Log : ListKind.Inbox);
        }
        catch (Exception ex)
        {
            Error.ActionButton = null;
            Error.Message = ex.Message;
            Error.IsClosable = true;
            Error.IsOpen = true;
        }
        finally { busy = false; }
    }

    Grid ProjectHistory(TaskList project)
    {
        var row = new Grid { Padding = new Thickness(0, 8, 0, 8) };
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = "已完成项目  ·  " + vm.PathLabel(project),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var button = new Button { Content = "恢复项目" };
        button.Click += async (_, _) => await ChangeList(project with { Completed = false });
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        return row;
    }
}

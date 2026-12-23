using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Thing4;

enum ListKind { Inbox, Today, Upcoming, Anytime, Someday, Log, Trash, Custom }
record TaskList(Guid Id, string Name, bool IsArea, Guid? AreaId = null, bool Completed = false,
    string Description = "", Section[]? Sections = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<Section> Groups => Sections ?? [];
}

record Section(Guid Id, string Name);
enum Bucket { Inbox, Active, Someday }

record Todo(Guid Id, string Title, string Notes = "", Bucket Bucket = Bucket.Inbox,
    DateOnly? Plan = null, DateOnly? Due = null, DateTimeOffset? Done = null, bool Deleted = false, Guid? ListId = null, Guid? SectionId = null, string[]? Tags = null)
{
    public bool Matches(ListKind list, DateOnly today)
    {
        if (Deleted) return list == ListKind.Trash;
        if (Done != null) return list == ListKind.Log;
        return list switch
        {
            ListKind.Inbox => Bucket == Bucket.Inbox,
            ListKind.Today => Plan <= today || Due <= today,
            ListKind.Upcoming => Plan > today || Due > today,
            ListKind.Anytime => Bucket == Bucket.Active && (Plan == null || Plan <= today),
            ListKind.Someday => Bucket == Bucket.Someday,
            _ => false
        };
    }

    public Todo MoveTo(Guid? id) => this with
    {
        ListId = id, SectionId = id == ListId ? SectionId : null, Bucket = id != null && Bucket == Bucket.Inbox ? Bucket.Active : Bucket
    };

    public static string[] ParseTags(string raw) => raw.Split([',', '，'], StringSplitOptions.RemoveEmptyEntries |
        StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public Todo Schedule(DateOnly? plan, DateOnly? due, Bucket bucket) =>
        this with { Plan = plan, Due = due, Bucket = plan != null ||
            (due != null && bucket == Bucket.Inbox) ? Bucket.Active : bucket };
}

class TaskStore(string path)
{
    SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false }.ToString());
        db.Open();
        return db;
    }

    public (List<Todo>, List<TaskList>) Read()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(cmd.ExecuteScalar());
        if (version > 2) throw new InvalidOperationException("数据库来自更高版本，请升级 Thing4。");
        if (version == 0)
        {
            using var tx = db.BeginTransaction();
            cmd.Transaction = tx;
            cmd.CommandText = """
                CREATE TABLE tasks(id TEXT PRIMARY KEY, data TEXT NOT NULL);
                PRAGMA user_version=1;
                """;
            cmd.ExecuteNonQuery();
            tx.Commit();
            cmd.Transaction = null;
        }
        if (version < 2)
        {
            using var tx = db.BeginTransaction();
            cmd.Transaction = tx;
            cmd.CommandText = """
                CREATE TABLE lists(id TEXT PRIMARY KEY, data TEXT NOT NULL);
                PRAGMA user_version=2;
                """;
            cmd.ExecuteNonQuery();
            tx.Commit();
            cmd.Transaction = null;
        }
        List<TaskList> lists = [];
        cmd.CommandText = "SELECT data FROM lists ORDER BY rowid";
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) lists.Add(JsonSerializer.Deserialize<TaskList>(reader.GetString(0))!);
        cmd.CommandText = "SELECT data FROM tasks ORDER BY rowid DESC";
        using var rows = cmd.ExecuteReader();
        List<Todo> items = [];
        while (rows.Read()) items.Add(JsonSerializer.Deserialize<Todo>(rows.GetString(0))!);
        return (items, lists);
    }

    public void SaveList(TaskList list, bool remove = false)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = remove ? "DELETE FROM lists WHERE id=$id" :
            "INSERT INTO lists VALUES($id,$data) ON CONFLICT(id) DO UPDATE SET data=excluded.data";
        cmd.Parameters.AddWithValue("$id", list.Id.ToString());
        if (!remove) cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(list));
        cmd.ExecuteNonQuery();
    }

    public void Save(Todo item)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tasks(id,data) VALUES($id,$data)
            ON CONFLICT(id) DO UPDATE SET data=excluded.data
            """;
        cmd.Parameters.AddWithValue("$id", item.Id.ToString());
        cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(item));
        cmd.ExecuteNonQuery();
    }
}

class TasksViewModel(TaskStore store, TimeProvider clock)
{
    public List<Todo> Items { get; private set; } = [];
    public ListKind Current { get; set; }
    public DateOnly Today => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
    public Todo Toggle(Todo item) => item with { Done = item.Done == null ? clock.GetUtcNow() : null };
    public List<TaskList> Lists { get; private set; } = [];
    public TaskList? Selected { get; set; }
    public TaskList? Find(Guid? id) => id == null ? null : Lists.Find(l => l.Id == id);
    public IEnumerable<TaskList> OrderedLists()
    {
        foreach (var list in Lists.Where(l => l.AreaId == null && !l.Completed))
        {
            yield return list;
            if (list.IsArea)
                foreach (var child in Lists.Where(l => l.AreaId == list.Id && !l.Completed))
                    yield return child;
        }
    }

    public string PathLabel(TaskList list) => Find(list.AreaId) is {} parent
        ? $"{parent.Name} / {list.Name}" : list.Name;

    public bool Contains(TaskList list, Todo t) => !t.Deleted && t.Done == null &&
        (t.ListId == list.Id || (list.IsArea && Find(t.ListId)?.AreaId == list.Id));

    public async Task LoadAsync() => (Items, Lists) = await Task.Run(store.Read);

    public async Task SaveListAsync(TaskList list, bool remove = false)
    {
        if (remove)
        {
            if (Items.Any(t => t.ListId == list.Id) || Lists.Any(l => l.AreaId == list.Id))
                throw new InvalidOperationException("请先移出子项目和任务，包括日志和废纸篓里的任务。");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(list.Name)) throw new InvalidOperationException("请输入名称。");
            if (list.AreaId != null && (list.IsArea || Find(list.AreaId)?.IsArea != true))
                throw new InvalidOperationException("项目只能归入领域。");
            if (list.Completed && (list.IsArea || Items.Any(t => Contains(list, t))))
                throw new InvalidOperationException("请先完成或移出剩余的任务。");
            if (Lists.Any(l => l.Id != list.Id && l.AreaId == list.AreaId && !l.Completed &&
                !list.Completed && l.Name.Equals(list.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("同一位置已有同名列表。");
        }
        if (list.Groups.Any(s => string.IsNullOrWhiteSpace(s.Name)) ||
            list.Groups.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != list.Groups.Count())
            throw new InvalidOperationException("分组名称不能为空或重复。");
        if (Items.Any(t => t.ListId == list.Id && t.SectionId != null && !list.Groups.Any(s => s.Id == t.SectionId)))
            throw new InvalidOperationException("请先移出分组内的任务，包括日志和废纸篓里的任务。");
        await Task.Run(() => store.SaveList(list, remove));
        int index = Lists.FindIndex(l => l.Id == list.Id);
        if (remove) Lists.RemoveAll(l => l.Id == list.Id);
        else if (index < 0) Lists.Add(list);
        else Lists[index] = list;
    }
    public async Task SaveAsync(Todo item)
    {
        if (item.ListId != null)
        {
            var target = Find(item.ListId) ?? throw new InvalidOperationException("找不到该列表。");
            if (target.Completed && !item.Deleted && item.Done == null)
                throw new InvalidOperationException("请先在日志中恢复所属项目，或编辑任务更改归属。");
            item = item.MoveTo(item.ListId);
        }
        if (item.SectionId != null && Find(item.ListId)?.Groups.Any(s => s.Id == item.SectionId) != true)
            throw new InvalidOperationException("分组不属于该项目。");
        await Task.Run(() => store.Save(item));
        var index = Items.FindIndex(t => t.Id == item.Id);
        if (index < 0) Items.Insert(0, item);
        else Items[index] = item;
    }

    public (int done, int total) Progress(TaskList project)
    {
        var tasks = Items.Where(t => !t.Deleted && t.ListId == project.Id).ToArray();
        return (tasks.Count(t => t.Done != null), tasks.Length);
    }

    public IEnumerable<Todo> Visible(string search, string? tag = null)
    {
        var today = Today;
        var query = Items.Where(t => (Current == ListKind.Custom
            ? Selected != null && Contains(Selected, t) : t.Matches(Current, today)) &&
            (tag == null || (t.Tags ?? []).Contains(tag, StringComparer.OrdinalIgnoreCase)) &&
            (t.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             t.Notes.Contains(search, StringComparison.OrdinalIgnoreCase)));
        return Current switch
        {
            ListKind.Log => query.OrderByDescending(t => t.Done),
            ListKind.Upcoming => query.OrderBy(t => new[] { t.Plan, t.Due }.Where(d => d > today).Min()),
            ListKind.Today => query.OrderBy(t => t.Due ?? DateOnly.MaxValue),
            _ => query
        };
    }
}

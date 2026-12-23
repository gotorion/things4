using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Thing4;

enum ListKind { Inbox, Today, Upcoming, Anytime, Someday, Log, Trash }
enum Bucket { Inbox, Active, Someday }

record Todo(Guid Id, string Title, string Notes = "", Bucket Bucket = Bucket.Inbox,
    DateOnly? Plan = null, DateOnly? Due = null, DateTimeOffset? Done = null, bool Deleted = false)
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

    public List<Todo> Read()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(cmd.ExecuteScalar());
        if (version > 1) throw new InvalidOperationException("数据库来自更高版本，请升级 Thing4。");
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
        cmd.CommandText = "SELECT data FROM tasks ORDER BY rowid DESC";
        using var rows = cmd.ExecuteReader();
        List<Todo> items = [];
        while (rows.Read()) items.Add(JsonSerializer.Deserialize<Todo>(rows.GetString(0))!);
        return items;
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
    public async Task LoadAsync() => Items = await Task.Run(store.Read);
    public async Task SaveAsync(Todo item)
    {
        await Task.Run(() => store.Save(item));
        var index = Items.FindIndex(t => t.Id == item.Id);
        if (index < 0) Items.Insert(0, item);
        else Items[index] = item;
    }

    public IEnumerable<Todo> Visible(string search)
    {
        var today = Today;
        var query = Items.Where(t => t.Matches(Current, today) &&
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

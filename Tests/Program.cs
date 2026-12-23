using Thing4;

var dir = Directory.CreateTempSubdirectory("thing4-");
try
{
    var path = Path.Combine(dir.FullName, "test.db");
    var clock = new TestTime();
    var vm = new TasksViewModel(new TaskStore(path), clock);
    await vm.LoadAsync();
    var today = vm.Today;
    var tomorrow = today.AddDays(1);
    var item = new Todo(Guid.NewGuid(), "买牛奶", "低脂");
    void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine($"PASS {label}");
    }

    Check(vm.Items.Count == 0, "新建数据库");
    await vm.SaveAsync(item);
    Check(item.Matches(ListKind.Inbox, today) && !item.Matches(ListKind.Today, today), "仅备注留在收件箱");
    var scheduled = item.Schedule(tomorrow, today, Bucket.Inbox);
    Check(scheduled.Matches(ListKind.Today, today) && scheduled.Matches(ListKind.Upcoming, today)
        && !scheduled.Matches(ListKind.Anytime, today), "截止早于计划");
    var later = item.Schedule(null, today.AddDays(-1), Bucket.Someday);
    Check(later.Matches(ListKind.Today, today) && !later.Matches(ListKind.Anytime, today), "搁置任务逾期");
    var planned = item.Schedule(tomorrow, tomorrow, Bucket.Inbox);
    await vm.SaveAsync(planned);
    vm.Current = ListKind.Upcoming;
    Check(vm.Visible("").Single() == planned, "计划和截止同日只显示一次");
    clock.Advance();
    vm.Current = ListKind.Today;
    Check(vm.Visible("低脂").Single() == planned && vm.Items.Count == 1, "跨天与备注搜索");
    await vm.SaveAsync(vm.Toggle(planned));
    Check(!vm.Visible("").Any(), "完成后离开今天");
    var reopened = new TasksViewModel(new TaskStore(path), clock) { Current = ListKind.Log };
    await reopened.LoadAsync();
    var done = reopened.Visible("").Single();
    Check(done.Done == clock.GetUtcNow(), "重启后日志保留完成时间");
    var restored = reopened.Toggle(done);
    Check(restored == planned, "恢复保留原始日期");
    await reopened.SaveAsync(restored with { Deleted = true });
    await vm.LoadAsync();
    Check(!vm.Visible("").Any() && vm.Items.Single().Matches(ListKind.Trash, vm.Today), "软删除持久化");
    var legacyPath = Path.Combine(dir.FullName, "legacy.db");
    using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={legacyPath};Pooling=False"))
    {
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE tasks(id TEXT PRIMARY KEY, data TEXT NOT NULL);
            INSERT INTO tasks VALUES($id,$json);
            PRAGMA user_version=1;
            """;
        cmd.Parameters.AddWithValue("$id", item.Id.ToString());
        cmd.Parameters.AddWithValue("$json", System.Text.Json.JsonSerializer.Serialize(new { item.Id, item.Title, item.Notes }));
        cmd.ExecuteNonQuery();
    }
    var migrated = new TasksViewModel(new TaskStore(legacyPath), clock);
    await migrated.LoadAsync();
    Check(migrated.Visible("").Single() == item && migrated.Lists.Count == 0, "旧数据库无损升级");
    var work = new TaskList(Guid.NewGuid(), "工作", true);
    var home = new TaskList(Guid.NewGuid(), "家庭", true);
    var project = new TaskList(Guid.NewGuid(), "整理", false, work.Id);
    foreach (var entry in new[] { work, home, project }) await migrated.SaveListAsync(entry);
    var assigned = item.MoveTo(project.Id);
    await migrated.SaveAsync(assigned);
    Check(!migrated.Visible("").Any() && migrated.Contains(work, assigned), "归入项目后离开收件箱并继承领域");
    var direct = new Todo(Guid.NewGuid(), "会议").MoveTo(work.Id);
    await migrated.SaveAsync(direct);
    migrated.Current = ListKind.Custom;
    migrated.Selected = work;
    Check(migrated.Visible("").Count() == 2, "领域聚合直接任务和项目任务");
    project = project with { AreaId = home.Id, Name = "整理书架" };
    await migrated.SaveListAsync(project);
    Check(migrated.Visible("").Single() == direct && migrated.Contains(home, assigned), "项目改名和跨领域移动");
    async Task Reject(TaskList list, bool remove, string label)
    {
        try { await migrated.SaveListAsync(list, remove); }
        catch (InvalidOperationException) { Check(true, label); return; }
        throw new Exception(label);
    }
    await Reject(home, true, "保护含项目的领域");
    await Reject(project, true, "保护含任务的项目");
    await Reject(project with { Completed = true }, false, "存在待办时不能完成项目");
    await migrated.SaveAsync(migrated.Toggle(assigned));
    await migrated.SaveListAsync(project with { Completed = true });
    await migrated.LoadAsync();
    Check(migrated.Find(project.Id)?.Completed == true && !migrated.OrderedLists().Any(l => l.Id == project.Id),
        "已完成项目重启后保持归档");
    await migrated.SaveListAsync(project with { AreaId = null });
    await migrated.SaveAsync(assigned);
    await migrated.LoadAsync();
    Check(migrated.OrderedLists().Any(l => l.Id == project.Id && l.AreaId == null) &&
        migrated.Items.Single(t => t.Id == assigned.Id) == assigned, "恢复为独立项目并保留任务");
    var section = new Section(Guid.NewGuid(), "准备");
    project = project with { AreaId = null, Sections = [section], Description = "项目说明" };
    await migrated.SaveListAsync(project);
    var tagged = assigned with { SectionId = section.Id, Tags = Todo.ParseTags("重点， Alice, alice,") };
    await migrated.SaveAsync(tagged);
    await migrated.LoadAsync();
    migrated.Selected = migrated.Find(project.Id);
    Check(migrated.Selected?.Description == "项目说明" && migrated.Selected.Groups.Single() == section, "项目说明和分组持久化");
    Check(migrated.Visible("牛奶", "ALICE").Single().Tags?.Length == 2 && !migrated.Visible("", "无").Any(), "标签去重与筛选");
    Check(tagged.MoveTo(work.Id).SectionId == null && tagged.MoveTo(project.Id).SectionId == section.Id, "跨项目清除分组");
    await Reject(project with { Sections = [] }, false, "不删除含任务的分组");
    await migrated.SaveAsync(migrated.Toggle(tagged));
    await migrated.SaveAsync(new Todo(Guid.NewGuid(), "下一个任务").MoveTo(project.Id));
    Check(migrated.Progress(project) == (1, 2), "项目进度");
}
finally { dir.Delete(true); }

class TestTime : TimeProvider
{
    DateTimeOffset now = new(2026,12,31,23,59,0,TimeSpan.Zero);
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance() => now = now.AddMinutes(2);
}

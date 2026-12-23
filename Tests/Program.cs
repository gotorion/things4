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
}
finally { dir.Delete(true); }

class TestTime : TimeProvider
{
    DateTimeOffset now = new(2026,12,31,23,59,0,TimeSpan.Zero);
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance() => now = now.AddMinutes(2);
}

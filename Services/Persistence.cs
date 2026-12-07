using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CollabWorkspace.Services;

public class WorkspaceRow
{
    [Key] public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime Created { get; set; }
    public string ChatJson { get; set; } = "[]";
}

public class FileRow
{
    [Key] public string Id { get; set; } = "";
    public string WorkspaceId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Content { get; set; } = "";
    public long Version { get; set; }
    public int Position { get; set; }
}

public class AppDb : DbContext
{
    public AppDb(DbContextOptions<AppDb> options) : base(options) { }
    public DbSet<WorkspaceRow> Workspaces => Set<WorkspaceRow>();
    public DbSet<FileRow> Files => Set<FileRow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<WorkspaceRow>().ToTable("workspaces");
        b.Entity<FileRow>().ToTable("files").HasIndex(f => f.WorkspaceId);
    }
}

/// <summary>
/// Live documents stay in memory. This loads everything at startup and writes
/// changed workspaces back to the database a couple of seconds after the last change.
/// </summary>
public class PersistenceService : BackgroundService
{
    private static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(2);

    private readonly WorkspaceService _svc;
    private readonly IDbContextFactory<AppDb> _factory;
    private readonly ILogger<PersistenceService> _log;
    private readonly HashSet<string> _dirty = new();

    public PersistenceService(WorkspaceService svc, IDbContextFactory<AppDb> factory, ILogger<PersistenceService> log)
    {
        _svc = svc; _factory = factory; _log = log;
    }

    // Runs before the app starts serving, so workspaces are loaded before anyone connects.
    public override async Task StartAsync(CancellationToken ct)
    {
        await using (var db = await _factory.CreateDbContextAsync(ct))
        {
            await db.Database.EnsureCreatedAsync(ct);

            var workspaces = await db.Workspaces.AsNoTracking().ToListAsync(ct);
            var files = await db.Files.AsNoTracking().OrderBy(f => f.Position).ToListAsync(ct);

            foreach (var w in workspaces)
            {
                var ws = new Workspace
                {
                    Id = w.Id,
                    Name = w.Name,
                    Created = DateTime.SpecifyKind(w.Created, DateTimeKind.Utc),
                };
                ws.Files.AddRange(files.Where(f => f.WorkspaceId == w.Id).Select(f => new WorkFile
                {
                    Id = f.Id, Name = f.Name, Content = f.Content, Version = f.Version,
                }));
                ws.Chat.AddRange(JsonSerializer.Deserialize<List<ChatMessage>>(w.ChatJson) ?? new());
                _svc.Restore(ws);
            }
            _log.LogInformation("Loaded {Count} workspace(s) from the database.", workspaces.Count);
        }

        _svc.Changed += OnChanged;
        await base.StartAsync(ct);
    }

    private void OnChanged(WorkspaceChange c)
    {
        if (c.Kind is ChangeKind.Presence or ChangeKind.Run) return;
        lock (_dirty) _dirty.Add(c.WorkspaceId);
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(FlushEvery, stop);
                await FlushAsync(CancellationToken.None);
            }
        }
        catch (OperationCanceledException) { }
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        _svc.Changed -= OnChanged;
        await base.StopAsync(ct);
        await FlushAsync(CancellationToken.None); // save anything still pending on shutdown
    }

    private async Task FlushAsync(CancellationToken ct)
    {
        string[] ids;
        lock (_dirty) { ids = _dirty.ToArray(); _dirty.Clear(); }

        foreach (var id in ids)
        {
            var ws = _svc.Get(id);
            if (ws is null) continue;

            WorkspaceRow row;
            List<FileRow> files;
            lock (ws.Lock)
            {
                row = new WorkspaceRow
                {
                    Id = ws.Id, Name = ws.Name, Created = ws.Created,
                    ChatJson = JsonSerializer.Serialize(ws.Chat),
                };
                files = ws.Files.Select((f, i) => new FileRow
                {
                    Id = f.Id, WorkspaceId = ws.Id, Name = f.Name,
                    Content = f.Content, Version = f.Version, Position = i,
                }).ToList();
            }

            try
            {
                await using var db = await _factory.CreateDbContextAsync(ct);

                var w = await db.Workspaces.FindAsync(new object[] { row.Id }, ct);
                if (w is null) db.Workspaces.Add(row);
                else { w.Name = row.Name; w.ChatJson = row.ChatJson; }

                var existing = await db.Files.Where(f => f.WorkspaceId == id).ToListAsync(ct);
                var keep = files.Select(f => f.Id).ToHashSet();
                db.Files.RemoveRange(existing.Where(f => !keep.Contains(f.Id)));

                foreach (var f in files)
                {
                    var e = existing.FirstOrDefault(x => x.Id == f.Id);
                    if (e is null) db.Files.Add(f);
                    else { e.Name = f.Name; e.Content = f.Content; e.Version = f.Version; e.Position = f.Position; }
                }

                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Failed to save workspace {Id}; will retry.", id);
                lock (_dirty) _dirty.Add(id);
            }
        }
    }
}

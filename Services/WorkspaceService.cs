using System.Collections.Concurrent;

namespace CollabWorkspace.Services;

public class Participant
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Color { get; init; } = "#ffffff";
    public string? ActiveFileId { get; set; }
    public int Line { get; set; } = 1;
    public int Col { get; set; } = 1;
}

public class WorkFile
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "untitled.txt";
    public string Content { get; set; } = "";
    public long Version { get; set; }
    public List<EditOp> History { get; } = new();
}

public record EditOp(long Version, int Start, int Delete, string Insert, string AuthorId);
public record EditAck(bool Ok, long Version, bool Transformed, string Hash);
public record FileSnapshot(string FileId, string Name, string Content, long Version, string Hash);
public record RunInfo(
    bool Running, bool Ok, string File, string Language, string By,
    string Status, string Output, string Time, DateTime At);
public record ChatMessage(string AuthorName, string AuthorColor, string Text, DateTime Time);

public enum ChangeKind { Edit, Files, Presence, Chat, Run }

public record WorkspaceChange(
    string WorkspaceId, ChangeKind Kind,
    string? FileId = null, EditOp? Op = null, string? Hash = null, bool Transformed = false);

public class Workspace
{
    public string Id { get; init; } = "";
    public string Name { get; set; } = "";
    public DateTime Created { get; init; } = DateTime.UtcNow;
    public List<WorkFile> Files { get; } = new();
    public Dictionary<string, Participant> Participants { get; } = new();
    public List<ChatMessage> Chat { get; } = new();
    public RunInfo? Run { get; set; }
    public object Lock { get; } = new();
}

public record WorkspaceSummary(string Id, string Name, int Files, int Online, DateTime Created);

public class WorkspaceService
{
    private static readonly string[] Palette =
    {
        "#f87171", "#fb923c", "#facc15", "#4ade80", "#2dd4bf",
        "#38bdf8", "#818cf8", "#c084fc", "#f472b6", "#a3e635",
    };

    private readonly ConcurrentDictionary<string, Workspace> _workspaces = new();

    // Limits so one visitor can't exhaust server memory.
    public const int MaxWorkspaces = 500;
    public const int MaxFilesPerWorkspace = 50;
    public const int MaxFileChars = 500_000;
    public const int MaxNameChars = 64;
    public const int MaxChatChars = 500;

    public event Action<WorkspaceChange>? Changed;

    // ---------- Hashing (must match wwwroot/js/editor.js) ----------
    public static string Hash(string s)
    {
        uint h = 5381;
        unchecked { foreach (var c in s) h = h * 33 + c; }
        return h.ToString("x") + ":" + s.Length;
    }

    // ---------- Workspaces ----------
    public Workspace? CreateWorkspace(string name)
    {
        if (_workspaces.Count >= MaxWorkspaces) return null;
        var id = Guid.NewGuid().ToString("N")[..8];
        name = (name ?? "").Trim();
        if (name.Length > 40) name = name[..40];
        var ws = new Workspace { Id = id, Name = name.Length == 0 ? $"workspace-{id}" : name };
        ws.Files.Add(new WorkFile
        {
            Name = "Program.cs",
            Content = "using System;\n\nclass Program\n{\n    static void Main()\n    {\n        Console.WriteLine(\"Hello, world\");\n    }\n}\n",
        });
        ws.Files.Add(new WorkFile { Name = "NOTES.md", Content = "# Notes\n\n" });
        _workspaces[id] = ws;
        Raise(new WorkspaceChange(id, ChangeKind.Files));
        return ws;
    }

    // Used by the persistence layer.
    public IEnumerable<Workspace> All() => _workspaces.Values;
    public void Restore(Workspace ws) => _workspaces[ws.Id] = ws;

    public Workspace? Get(string id) =>
        _workspaces.TryGetValue(id.Trim().ToLowerInvariant(), out var ws) ? ws : null;

    public IReadOnlyList<WorkspaceSummary> List() =>
        _workspaces.Values
            .OrderByDescending(w => w.Created)
            .Select(w =>
            {
                lock (w.Lock) return new WorkspaceSummary(w.Id, w.Name, w.Files.Count, w.Participants.Count, w.Created);
            })
            .ToList();

    // ---------- Presence ----------
    public Participant? Join(string workspaceId, string name)
    {
        var ws = Get(workspaceId);
        if (ws is null) return null;
        Participant p;
        lock (ws.Lock)
        {
            var used = ws.Participants.Values.Select(x => x.Color).ToHashSet();
            var color = Palette.FirstOrDefault(c => !used.Contains(c)) ?? Palette[ws.Participants.Count % Palette.Length];
            p = new Participant
            {
                Name = string.IsNullOrWhiteSpace(name) ? "anon" : (name.Trim().Length > 24 ? name.Trim()[..24] : name.Trim()),
                Color = color,
                ActiveFileId = ws.Files.FirstOrDefault()?.Id,
            };
            ws.Participants[p.Id] = p;
        }
        Raise(new WorkspaceChange(ws.Id, ChangeKind.Presence));
        return p;
    }

    public void Leave(string workspaceId, string participantId)
    {
        var ws = Get(workspaceId);
        if (ws is null) return;
        bool removed;
        lock (ws.Lock) removed = ws.Participants.Remove(participantId);
        if (removed) Raise(new WorkspaceChange(ws.Id, ChangeKind.Presence));
    }

    public void SetActive(string workspaceId, string participantId, string? fileId)
    {
        var ws = Get(workspaceId);
        if (ws is null) return;
        lock (ws.Lock)
        {
            if (!ws.Participants.TryGetValue(participantId, out var p)) return;
            p.ActiveFileId = fileId;
            p.Line = 1; p.Col = 1;
        }
        Raise(new WorkspaceChange(ws.Id, ChangeKind.Presence));
    }

    public void SetCursor(string workspaceId, string participantId, int line, int col)
    {
        var ws = Get(workspaceId);
        if (ws is null) return;
        lock (ws.Lock)
        {
            if (!ws.Participants.TryGetValue(participantId, out var p)) return;
            if (p.Line == line && p.Col == col) return;
            p.Line = line; p.Col = col;
        }
        Raise(new WorkspaceChange(ws.Id, ChangeKind.Presence));
    }

    public List<Participant> Participants(string workspaceId)
    {
        var ws = Get(workspaceId);
        if (ws is null) return new();
        lock (ws.Lock) return ws.Participants.Values.OrderBy(p => p.Name).ToList();
    }

    // ---------- Files ----------
    public List<(string Id, string Name)> FileList(string workspaceId)
    {
        var ws = Get(workspaceId);
        if (ws is null) return new();
        lock (ws.Lock) return ws.Files.Select(f => (f.Id, f.Name)).ToList();
    }

    public WorkFile? AddFile(string workspaceId, string name)
    {
        var ws = Get(workspaceId);
        name = name.Trim();
        if (ws is null || name.Length == 0 || name.Length > MaxNameChars) return null;
        WorkFile f;
        lock (ws.Lock)
        {
            if (ws.Files.Count >= MaxFilesPerWorkspace) return null;
            if (ws.Files.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return null;
            f = new WorkFile { Name = name };
            ws.Files.Add(f);
        }
        Raise(new WorkspaceChange(ws.Id, ChangeKind.Files));
        return f;
    }

    public bool RenameFile(string workspaceId, string fileId, string newName)
    {
        var ws = Get(workspaceId);
        newName = newName.Trim();
        if (ws is null || newName.Length == 0 || newName.Length > MaxNameChars) return false;
        lock (ws.Lock)
        {
            var f = ws.Files.FirstOrDefault(x => x.Id == fileId);
            if (f is null) return false;
            if (ws.Files.Any(x => x.Id != fileId && x.Name.Equals(newName, StringComparison.OrdinalIgnoreCase))) return false;
            f.Name = newName;
        }
        Raise(new WorkspaceChange(ws.Id, ChangeKind.Files));
        return true;
    }

    public bool DeleteFile(string workspaceId, string fileId)
    {
        var ws = Get(workspaceId);
        if (ws is null) return false;
        lock (ws.Lock)
        {
            var f = ws.Files.FirstOrDefault(x => x.Id == fileId);
            if (f is null) return false;
            ws.Files.Remove(f);
            foreach (var p in ws.Participants.Values.Where(p => p.ActiveFileId == fileId))
                p.ActiveFileId = ws.Files.FirstOrDefault()?.Id;
        }
        Raise(new WorkspaceChange(ws.Id, ChangeKind.Files));
        return true;
    }

    public FileSnapshot? Snapshot(string workspaceId, string fileId)
    {
        var ws = Get(workspaceId);
        if (ws is null) return null;
        lock (ws.Lock)
        {
            var f = ws.Files.FirstOrDefault(x => x.Id == fileId);
            return f is null ? null : new FileSnapshot(f.Id, f.Name, f.Content, f.Version, Hash(f.Content));
        }
    }

    // ---------- Editing ----------
    /// <summary>
    /// Applies a splice (replace [start, start+delete) with insert) that was made against baseVersion.
    /// It is transformed against edits from other authors that landed since then.
    /// </summary>
    public EditAck ApplyEdit(string workspaceId, string fileId, string authorId,
                             long baseVersion, int start, int delete, string insert)
    {
        var ws = Get(workspaceId);
        if (ws is null) return new EditAck(false, 0, false, "");

        EditOp op;
        string hash;
        bool transformed = false;

        lock (ws.Lock)
        {
            var f = ws.Files.FirstOrDefault(x => x.Id == fileId);
            if (f is null) return new EditAck(false, 0, false, "");

            foreach (var prior in f.History.Where(h => h.Version > baseVersion && h.AuthorId != authorId))
            {
                transformed = true;
                var pEnd = prior.Start + prior.Delete;
                var myEnd = start + delete;
                if (pEnd <= start)
                {
                    start += prior.Insert.Length - prior.Delete;
                }
                else if (prior.Start >= myEnd)
                {
                    // entirely after our range: no shift
                }
                else
                {
                    var overlap = Math.Min(myEnd, pEnd) - Math.Max(start, prior.Start);
                    delete -= Math.Max(0, overlap);
                    if (prior.Start < start) start = prior.Start + prior.Insert.Length;
                }
            }

            start = Math.Clamp(start, 0, f.Content.Length);
            delete = Math.Clamp(delete, 0, f.Content.Length - start);

            // Too large: refuse; the client re-syncs and drops the edit.
            if (f.Content.Length - delete + insert.Length > MaxFileChars)
                return new EditAck(false, f.Version, false, "");

            f.Content = string.Concat(f.Content.AsSpan(0, start), insert, f.Content.AsSpan(start + delete));
            f.Version++;
            op = new EditOp(f.Version, start, delete, insert, authorId);
            f.History.Add(op);
            if (f.History.Count > 500) f.History.RemoveRange(0, f.History.Count - 500);
            hash = Hash(f.Content);
        }

        Raise(new WorkspaceChange(ws.Id, ChangeKind.Edit, fileId, op, hash, transformed));
        return new EditAck(true, op.Version, transformed, hash);
    }

    // ---------- Chat ----------
    public void PostChat(string workspaceId, string participantId, string text)
    {
        var ws = Get(workspaceId);
        text = text.Trim();
        if (text.Length > MaxChatChars) text = text[..MaxChatChars];
        if (ws is null || text.Length == 0) return;
        lock (ws.Lock)
        {
            if (!ws.Participants.TryGetValue(participantId, out var p)) return;
            ws.Chat.Add(new ChatMessage(p.Name, p.Color, text, DateTime.UtcNow));
            if (ws.Chat.Count > 300) ws.Chat.RemoveAt(0);
        }
        Raise(new WorkspaceChange(ws.Id, ChangeKind.Chat));
    }

    public List<ChatMessage> ChatLog(string workspaceId)
    {
        var ws = Get(workspaceId);
        if (ws is null) return new();
        lock (ws.Lock) return ws.Chat.ToList();
    }

    // ---------- Shared run output ----------
    public RunInfo? GetRun(string workspaceId) => Get(workspaceId)?.Run;

    /// <summary>Starts a run unless one is already in progress in this workspace.</summary>
    public bool TryBeginRun(string workspaceId, RunInfo info)
    {
        var ws = Get(workspaceId);
        if (ws is null) return false;
        lock (ws.Lock)
        {
            if (ws.Run is { Running: true }) return false;
            ws.Run = info;
        }
        Raise(new WorkspaceChange(ws.Id, ChangeKind.Run));
        return true;
    }

    public void FinishRun(string workspaceId, RunInfo info)
    {
        var ws = Get(workspaceId);
        if (ws is null) return;
        lock (ws.Lock) ws.Run = info;
        Raise(new WorkspaceChange(ws.Id, ChangeKind.Run));
    }

    private void Raise(WorkspaceChange change) => Changed?.Invoke(change);
}

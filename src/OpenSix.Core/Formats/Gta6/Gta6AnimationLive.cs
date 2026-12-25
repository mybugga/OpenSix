namespace OpenSix.Core.Formats.Gta6;

/// <summary>What the command line can ask of an open Scene Builder window.</summary>
public enum Gta6LiveCommand { State, Edit, GoTo, Play, Pause, Undo, Redo, Save, View }

public sealed record Gta6LiveRequest(Gta6LiveCommand Command)
{
    public IReadOnlyList<Gta6AnimationEdit>? Edits { get; init; }
    public int? Frame { get; init; }
    public string? Bone { get; init; }

    /// <summary>The ped or object to go to.</summary>
    public string? Who { get; init; }

    /// <summary>Where to save the project: null for the file it was opened from.</summary>
    public string? File { get; init; }
    public Gta6PosePictureOptions? Picture { get; init; }
}

/// <summary>An open window's animation and what its user is looking at.</summary>
/// <param name="Project">The project as its file would hold it.</param>
/// <param name="Who">The ped or object the user has picked: the bone and the selected keys are its.</param>
/// <param name="Revision">Goes up with every change.</param>
/// <param name="ChangedBy">Who made the last change: "user", "cli", or null before the first.</param>
public sealed record Gta6LiveState(string Project, string? File, bool Unsaved, int Frame, string? Who, string? Bone, IReadOnlyList<Gta6KeyPlace> SelectedKeys,
    bool Playing, int Revision, string? ChangedBy);

public sealed record Gta6LiveReply(Gta6LiveState? State = null, byte[]? Picture = null, string? Error = null) : IGta6LiveReply;

/// <summary>Open Scene Builder windows, worked on from the command line (<see cref="Gta6LivePipe{TRequest, TReply}"/>).</summary>
public static class Gta6AnimationLive
{
    static readonly Gta6LivePipe<Gta6LiveRequest, Gta6LiveReply> Pipe = new("OpenSix.AnimationBuilder.", "Scene Builder", error => new Gta6LiveReply(Error: error));

    /// <summary>Answers requests until cancelled. An <paramref name="answer"/> that fails is told to the one who asked.</summary>
    public static Task Listen(Func<Gta6LiveRequest, Task<Gta6LiveReply>> answer, CancellationToken cancellation) => Pipe.Listen(answer, cancellation);

    /// <summary>The open windows, by the pipe each listens on, with their state.</summary>
    public static IReadOnlyList<(string Pipe, Gta6LiveState State)> Windows() =>
        [.. Pipe.AskAll(new Gta6LiveRequest(Gta6LiveCommand.State)).Where(window => window.Reply.State != null).Select(window => (window.Pipe, window.Reply.State!))];

    /// <summary>Asks a window; its answer, or an exception with what it says went wrong.</summary>
    public static Gta6LiveReply Ask(string pipeName, Gta6LiveRequest request) => Pipe.Ask(pipeName, request);
}

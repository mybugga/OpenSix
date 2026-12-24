namespace OpenSix.Core.Formats.Gta6;

/// <summary>What the command line can ask of an open Particle Builder window.</summary>
public enum Gta6ParticleCommand { State, Edit, Undo, Redo, Save }

public sealed record Gta6ParticleRequest(Gta6ParticleCommand Command)
{
    public IReadOnlyList<Gta6ParticleEdit>? Edits { get; init; }

    /// <summary>Where to save the project: null for the file it was opened from.</summary>
    public string? File { get; init; }
}

/// <summary>An open window's effect and what its user is looking at.</summary>
/// <param name="Project">The project as its file would hold it.</param>
/// <param name="Layer">The layer whose settings show; null for the whole effect's.</param>
/// <param name="Revision">Goes up with every change.</param>
/// <param name="ChangedBy">Who made the last change: "user", "cli", or null before the first.</param>
public sealed record Gta6ParticleState(string Project, string? File, bool Unsaved, string? Layer, int Revision, string? ChangedBy);

public sealed record Gta6ParticleReply(Gta6ParticleState? State = null, string? Error = null) : IGta6LiveReply;

/// <summary>Open Particle Builder windows, worked on from the command line (<see cref="Gta6LivePipe{TRequest, TReply}"/>).</summary>
public static class Gta6ParticleLive
{
    static readonly Gta6LivePipe<Gta6ParticleRequest, Gta6ParticleReply> Pipe = new("OpenSix.ParticleBuilder.", "Particle Builder", error => new Gta6ParticleReply(Error: error));

    /// <summary>Answers requests until cancelled. An <paramref name="answer"/> that fails is told to the one who asked.</summary>
    public static Task Listen(Func<Gta6ParticleRequest, Task<Gta6ParticleReply>> answer, CancellationToken cancellation) => Pipe.Listen(answer, cancellation);

    /// <summary>The open windows, by the pipe each listens on, with their state.</summary>
    public static IReadOnlyList<(string Pipe, Gta6ParticleState State)> Windows() =>
        [.. Pipe.AskAll(new Gta6ParticleRequest(Gta6ParticleCommand.State)).Where(window => window.Reply.State != null).Select(window => (window.Pipe, window.Reply.State!))];

    /// <summary>Asks a window; its state after that, or an exception with what it says went wrong.</summary>
    public static Gta6ParticleState Ask(string pipeName, Gta6ParticleRequest request) => Pipe.Ask(pipeName, request).State!;
}

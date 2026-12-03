using System.Text.Json.Nodes;

namespace Watcher;

/// <summary>Finds the named volumes an orphaned container leaves behind, and which of them nothing else mounts.</summary>
public static class OrphanVolumes
{
    private const int InspectBatch = 40;

    /// <summary>The names of the volumes (not bind mounts) the container mounts, from <c>container inspect</c>.</summary>
    public static async Task<IReadOnlyList<string>> MountedByAsync(ICommandRunner runner, string container, CancellationToken token)
    {
        var inspect = await runner.RunAsync(["container", "inspect", "--format", "json", container], token);

        return Names(Inspection.Objects(inspect.RequireSuccess()));
    }

    /// <summary>The candidates that no container in the full listing mounts. A container that cannot be inspected fails the check.</summary>
    public static async Task<IReadOnlyList<string>> UnusedAsync(ICommandRunner runner, IReadOnlyList<string> candidates, CancellationToken token)
    {
        var listing = await runner.RunAsync(["list", "--all", "--format", "json"], token);
        var names = Wslc.JsonLines(listing.RequireSuccess()).Select(row => row.Text("Names")).ToList();
        if (names.Any(name => !ControlCommands.IsContainerName(name)))
        {
            throw new InvalidOperationException("A container name could not be verified, so no volume was removed.");
        }
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var batch in names.Chunk(InspectBatch))
        {
            var inspect = await runner.RunAsync(["container", "inspect", "--format", "json", .. batch], token);
            used.UnionWith(Names(Inspection.Objects(inspect.RequireSuccess())));
        }

        return candidates.Where(volume => !used.Contains(volume)).ToList();
    }

    public static ActivityEvent Removed(long at, string container, string title, string volume, bool ok, string output, long ms) =>
        new(at, ActivityKind.Action, container,
            ok ? $"Removed volume {volume}, last used by {title}" : $"wslc volume remove failed for {volume} of {title}: {output.Trim().Split('\n')[0].Trim()}",
            new() { ["op"] = "volume-remove", ["source"] = Removal.Limit, ["ok"] = ok, ["volume"] = volume, ["output"] = output.Trim(), ["ms"] = ms });

    public static ActivityEvent Kept(long at, string container, string title, IReadOnlyList<string> volumes, string reason) =>
        new(at, ActivityKind.Action, container,
            volumes.Count == 0 ? $"Removed no volumes of {title}: {reason}" : $"Kept {volumes.Count} {(volumes.Count == 1 ? "volume" : "volumes")} of {title}: {reason}",
            new() { ["op"] = "volume-remove", ["source"] = Removal.Limit, ["ok"] = false, ["volumes"] = new JsonArray(volumes.Select(v => (JsonNode)v).ToArray()), ["output"] = reason });

    private static List<string> Names(IEnumerable<JsonObject> containers) =>
        containers.SelectMany(container => container["Mounts"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(mount => mount["Type"]?.ToString() == "volume" && ControlCommands.IsContainerName(mount["Name"]?.ToString() ?? ""))
            .Select(mount => mount["Name"]!.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToList();
}

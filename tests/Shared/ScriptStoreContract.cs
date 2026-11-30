using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Tests.Shared;

/// <summary>
/// The script store every provider must offer: one row per script or library in a namespace, large enough for sources
/// and a version history, changed only at its current version, deletable, with a stamp that changes on every write.
/// </summary>
public abstract class ScriptStoreContract
{
    private const string ScriptName = "Scripts.SendReminder";
    private const string LibraryName = "dayjs";

    /// <summary>A store bound to <paramref name="applicationNamespace"/>; stores for different namespaces share one database.</summary>
    protected abstract Task<ITickerScriptStore> NewStoreAsync(string applicationNamespace);

    private readonly string _namespace = "scripts-" + Guid.NewGuid().ToString("N")[..8];

    private static TickerScriptRow Row(Guid id, string kind, string name, string json)
        => new() { Id = id, Kind = kind, Name = name, StateJson = json };

    // A script row holds a draft, a published source and up to ten earlier sources, so it is large.
    private static string State(string marker, int sourceKilobytes = 60)
        => "{\"marker\":\"" + marker + "\",\"source\":\"" + new string('x', sourceKilobytes * 1024) + "\"}";

    [Fact]
    public async Task Script_row_round_trips_whole_and_changes_only_at_its_current_version()
    {
        var store = await NewStoreAsync(_namespace);
        Assert.True(store.HasScriptTable);
        var id = Guid.NewGuid();
        var json = State("first");
        Assert.True(json.Length > 60_000);

        var created = await store.CreateScriptRowAsync(Row(id, TickerScriptRowKinds.Script, ScriptName, json));
        Assert.Equal((id, 1L, ScriptName, TickerScriptRowKinds.Script), (created.Id, created.Version, created.Name, created.Kind));

        var read = await store.GetScriptRowAsync(id);
        Assert.NotNull(read);
        Assert.Equal(json, read.StateJson);
        Assert.Equal(TickerScriptRowKinds.Script, read.Kind);
        Assert.NotEqual(default, read.CreatedAtUtc);

        var next = read.Copy();
        next.StateJson = State("second");
        var updated = await store.UpdateScriptRowAsync(next, read.Version);
        Assert.NotNull(updated);
        Assert.Equal(2, updated.Version);
        Assert.Equal(next.StateJson, (await store.GetScriptRowAsync(id))!.StateJson);

        // A writer that read version 1 loses; the dashboard reloads and retries.
        var stale = read.Copy();
        stale.StateJson = State("stale", 1);
        Assert.Null(await store.UpdateScriptRowAsync(stale, read.Version));
        Assert.Equal(next.StateJson, (await store.GetScriptRowAsync(id))!.StateJson);

        Assert.Contains(await store.ListScriptRowsAsync(), r => r.Id == id);
    }

    [Fact]
    public async Task Creating_an_existing_script_row_fails_and_leaves_the_first_one()
    {
        var store = await NewStoreAsync(_namespace);
        var id = Guid.NewGuid();
        var first = State("winner", 1);
        await store.CreateScriptRowAsync(Row(id, TickerScriptRowKinds.Script, ScriptName, first));

        await Assert.ThrowsAnyAsync<Exception>(() =>
            store.CreateScriptRowAsync(Row(id, TickerScriptRowKinds.Script, ScriptName, State("loser", 1))));
        var read = await store.GetScriptRowAsync(id);
        Assert.Equal(first, read!.StateJson);
        Assert.Equal(1, read.Version);
    }

    [Fact]
    public async Task Stamp_changes_on_create_update_and_delete_and_deleting_removes_the_row()
    {
        var store = await NewStoreAsync(_namespace);
        var empty = await store.GetScriptStoreStampAsync();

        var script = await store.CreateScriptRowAsync(Row(Guid.NewGuid(), TickerScriptRowKinds.Script, ScriptName, State("a", 1)));
        var afterCreate = await store.GetScriptStoreStampAsync();
        Assert.NotEqual(empty, afterCreate);
        Assert.Equal(afterCreate, await store.GetScriptStoreStampAsync());

        var library = await store.CreateScriptRowAsync(Row(Guid.NewGuid(), TickerScriptRowKinds.Library, LibraryName, State("lib", 1)));
        var afterLibrary = await store.GetScriptStoreStampAsync();
        Assert.NotEqual(afterCreate, afterLibrary);
        Assert.Equal(2, (await store.ListScriptRowsAsync()).Count);
        Assert.Equal(TickerScriptRowKinds.Library, (await store.GetScriptRowAsync(library.Id))!.Kind);

        var changed = script.Copy();
        changed.StateJson = State("b", 1);
        Assert.NotNull(await store.UpdateScriptRowAsync(changed, script.Version));
        var afterUpdate = await store.GetScriptStoreStampAsync();
        Assert.NotEqual(afterLibrary, afterUpdate);

        Assert.True(await store.DeleteScriptRowAsync(script.Id));
        Assert.False(await store.DeleteScriptRowAsync(script.Id));
        Assert.Null(await store.GetScriptRowAsync(script.Id));
        var afterDelete = await store.GetScriptStoreStampAsync();
        Assert.NotEqual(afterUpdate, afterDelete);
        Assert.Equal([library.Id], (await store.ListScriptRowsAsync()).Select(r => r.Id));
    }

    [Fact]
    public async Task Same_names_in_two_namespaces_keep_two_isolated_rows()
    {
        var otherNamespace = _namespace + "-other";
        var a = await NewStoreAsync(_namespace);
        var b = await NewStoreAsync(otherNamespace);
        var aId = Guid.NewGuid();
        var bId = Guid.NewGuid();

        await a.CreateScriptRowAsync(Row(aId, TickerScriptRowKinds.Script, ScriptName, State("a", 1)));
        await b.CreateScriptRowAsync(Row(bId, TickerScriptRowKinds.Script, ScriptName, State("b", 1)));

        Assert.Contains("\"a\"", (await a.GetScriptRowAsync(aId))!.StateJson);
        Assert.Contains("\"b\"", (await b.GetScriptRowAsync(bId))!.StateJson);
        Assert.Null(await a.GetScriptRowAsync(bId));
        Assert.Null(await b.GetScriptRowAsync(aId));
        Assert.Equal([aId], (await a.ListScriptRowsAsync()).Select(r => r.Id));
        Assert.Equal([bId], (await b.ListScriptRowsAsync()).Select(r => r.Id));
        Assert.NotEqual(await a.GetScriptStoreStampAsync(), await b.GetScriptStoreStampAsync());

        Assert.False(await a.DeleteScriptRowAsync(bId));
        Assert.NotNull(await b.GetScriptRowAsync(bId));
    }
}

namespace TickerQ.EntityFrameworkCore.Entities;

public sealed class WorkerRunEntity
{
    public string ApplicationNamespaceKey { get; set; }
    public string Key { get; set; }
    public long Version { get; set; }
    public string StateJson { get; set; }
}

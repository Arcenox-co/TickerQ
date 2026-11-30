using TickerQ.Utilities.Enums;

namespace TickerQ.Utilities.DashboardDtos
{
    public class CronTickerQueryFilter
    {
        public string FunctionName { get; set; }
        /// <summary>Exact registered function key, including the worker qualifier for remote functions.</summary>
        public string FunctionKey { get; set; }
        /// <summary>Root function target. Null includes all nodes, an empty string selects scheduler functions, and a name selects that SDK worker.</summary>
        public string WorkerName { get; set; }
        public TickerStatus[] LastRunStatuses { get; set; }
        public string Expression { get; set; }
        public string Search { get; set; }
        public string SortBy { get; set; }
        public bool SortDescending { get; set; }
        public int PageNumber { get; set; } = 1;
        public int PageSize { get; set; } = 20;
    }
}

using System;
using TickerQ.Utilities.Enums;

namespace TickerQ.Utilities.DashboardDtos
{
    public class TimeTickerQueryFilter
    {
        public string FunctionName { get; set; }
        /// <summary>Exact registered function key, including the worker qualifier for remote functions.</summary>
        public string FunctionKey { get; set; }
        /// <summary>Root function target. Null includes all nodes, an empty string selects scheduler functions, and a name selects that SDK worker.</summary>
        public string WorkerName { get; set; }
        public TickerStatus[] Statuses { get; set; }
        public DateTime? ScheduledFrom { get; set; }
        public DateTime? ScheduledTo { get; set; }
        public DateTime? ExecutedFrom { get; set; }
        public DateTime? ExecutedTo { get; set; }
        public bool? ParentOnly { get; set; }
        public bool? HasChildren { get; set; }
        public string Search { get; set; }
        public string SortBy { get; set; }
        public bool SortDescending { get; set; } = true;
        public int PageNumber { get; set; } = 1;
        public int PageSize { get; set; } = 20;
    }
}

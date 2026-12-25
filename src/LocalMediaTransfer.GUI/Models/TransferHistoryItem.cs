namespace LocalMediaTransfer.GUI.Models
{
    public sealed class TransferHistoryItem
    {
        public string? ReportPath { get; init; }
        public Services.TransferHistoryData? MobileSession { get; init; }
        public bool HasReport => ReportPath != null || MobileSession != null;
        public string ReportAction => HasReport ? "Report" : "Missing";
        public string ReportHint => MobileSession != null ? "Export this session as JSON and show it in Explorer" :
            ReportPath != null ? "Show this JSON report in Explorer" : "Report unavailable";
        public string Title { get; set; } = "";
        public string Outcome { get; set; } = "";
        public string ContentBreakdown { get; set; } = "";
        public string UploadedSize { get; set; } = "";
        public string AverageSpeed { get; set; } = "";
        public string PeakSpeed { get; set; } = "";
        public string Time { get; set; } = "";
    }
}

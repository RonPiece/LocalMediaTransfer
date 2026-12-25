using System;
using System.Collections.Generic;
using System.Linq;

namespace LocalMediaTransfer.GUI.Features.Send;

public enum SendState
{
    Consent,
    Searching,
    ReceiverSelected,
    Pairing,
    Connected,
    FileSelection,
    Preparing,
    WaitingForApproval,
    Uploading,
    Completed,
    Mixed,
    Cancelled,
    Error
}

public static class SendStateMachine
{
    internal static string DisplayName(string? saved, string? nearby, string? address)
    {
        foreach (var label in new[] { saved, nearby })
            if (!string.IsNullOrWhiteSpace(label) && !System.Net.IPAddress.TryParse(label, out _))
                return label.Trim();
        return string.IsNullOrWhiteSpace(address) ? "Windows computer" : address;
    }

    internal static double BytePercent(long acknowledged, long planned) =>
        planned <= 0 ? 0 : Math.Clamp(100d * acknowledged / planned, 0, 100);

    internal static string[] NewPaths(IEnumerable<string> queued, IEnumerable<string> added) =>
        added.Except(queued, StringComparer.OrdinalIgnoreCase).ToArray();

    public static bool CanSelectFiles(SendState state) => state is
        SendState.Connected or SendState.FileSelection or SendState.Completed or
        SendState.Mixed or SendState.Cancelled or SendState.Error;

    public static bool CanSend(SendState state, int fileCount) =>
        fileCount > 0 && state is SendState.FileSelection or SendState.Completed or
            SendState.Mixed or SendState.Cancelled or SendState.Error;
}

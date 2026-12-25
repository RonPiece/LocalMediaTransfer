using System;
using LocalMediaTransfer.GUI.Models;
using LocalMediaTransfer.GUI.AppServices;
using Microsoft.UI.Xaml.Media;

namespace LocalMediaTransfer.GUI.Features.Network
{
    public static class ConnectionHistoryMapper
    {
        public static bool TryMap(LogEntry logEntry, out ConnectionEntry entry)
        {
            string message = logEntry.Message?.Trim() ?? string.Empty;

            if (message.Length == 0)
            {
                entry = default!;
                return false;
            }

            foreach (var (prefix, title, accepted) in PairingEvents)
            {
                if (!message.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                entry = Create(logEntry.Time, title, message[prefix.Length..].Trim(),
                    accepted ? "\uE73E" : "\uE711", accepted ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");
                return true;
            }

            if (message.Contains("Device connected:", StringComparison.OrdinalIgnoreCase))
            {
                var ip = message[(message.IndexOf(':') + 1)..].Trim();
                entry = Create(logEntry.Time, "Device connected",
                    string.IsNullOrWhiteSpace(ip) ? "Remote device" : ip,
                    "\uE774", "SystemFillColorSuccessBrush");
                return true;
            }

            if (message.Contains("Save folder changed", StringComparison.OrdinalIgnoreCase))
            {
                entry = Create(logEntry.Time, "Save folder changed",
                    "Server restarted", "\uE777", "SystemFillColorCautionBrush");
                return true;
            }

            if (message.Contains("Port changed", StringComparison.OrdinalIgnoreCase))
            {
                entry = Create(logEntry.Time, "Port changed",
                    "Server restarted", "\uE777", "SystemFillColorCautionBrush");
                return true;
            }

            if (message.Contains("Server restarted", StringComparison.OrdinalIgnoreCase))
            {
                entry = Create(logEntry.Time, "Server restarted",
                    "Restart initiated", "\uE777", "SystemFillColorCautionBrush");
                return true;
            }

            if (NetworkLogService.IsReceiverConnected(message))
            {
                entry = Create(logEntry.Time, "Receiver connected",
                    "Authenticated local connection", "\uE774", "SystemFillColorSuccessBrush");
                return true;
            }

            if (message.Contains("Server stopped", StringComparison.OrdinalIgnoreCase))
            {
                entry = Create(logEntry.Time, "Server stopped",
                    "Incoming transfers off", "\uE711", "SystemFillColorCriticalBrush");
                return true;
            }

            if (message.Contains("Lost connection to server", StringComparison.OrdinalIgnoreCase))
            {
                entry = Create(logEntry.Time, "Server connection lost",
                    "Local receiver disconnected", "\uE711", "SystemFillColorCriticalBrush");
                return true;
            }

            if (message.StartsWith("[Server Error]", StringComparison.OrdinalIgnoreCase))
            {
                entry = Create(logEntry.Time, "Server error",
                    message, "\uE783", "SystemFillColorCautionBrush");
                return true;
            }

            entry = default!;
            return false;
        }

        private static readonly (string Prefix, string Title, bool Accepted)[] PairingEvents =
        [
            ("Phone approved:", "Phone approved", true),
            ("Phone denied:", "Phone declined", false),
            ("Windows pairing denied:", "PC pairing declined", false),
            ("Windows pairing completed:", "PC paired", true),
            ("Saved PC reconnected:", "PC reconnected", true),
            ("Windows receiver verified:", "Destination verified", true),
            ("Receiver restart requested.", "Restart requested", true)
        ];

        private static ConnectionEntry Create(
            string time,
            string deviceInfo,
            string detail,
            string icon,
            string brushResourceKey)
        {
            return new ConnectionEntry
            {
                Time = time,
                DeviceInfo = deviceInfo,
                Detail = detail,
                Icon = icon,
                IconColor = (Brush)Microsoft.UI.Xaml.Application.Current.Resources[brushResourceKey]
            };
        }
    }
}

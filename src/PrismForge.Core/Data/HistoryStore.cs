using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismForge.Core.Models;

namespace PrismForge.Core.Data;

public sealed record PersistedPhotoRecord(
    string Id,
    string FileName,
    string FilePath,
    int Width,
    int Height,
    string FormatBadge,
    string ExifSummary,
    long LastEditedEpochMs,
    float Megapixels);

public sealed record PersistedSnapshotStack(
    string? ActiveSnapshotId,
    List<EditSnapshot> Snapshots);

public sealed class HistoryStore
{
    public const int MaxRecentItems = 40;
    public const int MaxSnapshotsPerPhoto = 25;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly object _lock = new();
    private readonly string _baseDir;

    private string RecentFile => Path.Combine(_baseDir, "recent_edits.json");

    public HistoryStore(string baseDir)
    {
        _baseDir = baseDir;
    }

    private string SnapshotsFileFor(string photoId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(photoId));
        string key = Convert.ToHexString(hash[..8]).ToLowerInvariant();
        return Path.Combine(_baseDir, $"snapshots_{key}.json");
    }

    public List<PersistedPhotoRecord> LoadRecentPhotos()
    {
        lock (_lock)
        {
            if (!File.Exists(RecentFile)) return [];
            try
            {
                return JsonSerializer.Deserialize<List<PersistedPhotoRecord>>(
                    File.ReadAllText(RecentFile, Encoding.UTF8), JsonOpts) ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public void SaveRecentPhotos(IEnumerable<PersistedPhotoRecord> records)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(_baseDir);
            var list = records.Take(MaxRecentItems).ToList();
            WriteAtomically(RecentFile, JsonSerializer.Serialize(list, JsonOpts));
        }
    }

    public void UpsertRecentPhoto(PersistedPhotoRecord record)
    {
        lock (_lock)
        {
            var current = LoadRecentPhotos()
                .Where(r => r.Id != record.Id && !string.Equals(r.FilePath, record.FilePath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            current.Insert(0, record);
            SaveRecentPhotos(current);
        }
    }

    public void RemoveRecentPhoto(string photoId)
    {
        lock (_lock)
        {
            var remaining = LoadRecentPhotos().Where(r => r.Id != photoId).ToList();
            SaveRecentPhotos(remaining);
            string snap = SnapshotsFileFor(photoId);
            try { if (File.Exists(snap)) File.Delete(snap); } catch { }
        }
    }

    public void SaveSnapshotStack(string photoId, IEnumerable<EditSnapshot> snapshots, string? activeSnapshotId)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(_baseDir);
            var stack = new PersistedSnapshotStack(activeSnapshotId, snapshots.Take(MaxSnapshotsPerPhoto).ToList());
            WriteAtomically(SnapshotsFileFor(photoId), JsonSerializer.Serialize(stack, JsonOpts));
        }
    }

    public PersistedSnapshotStack? LoadSnapshotStack(string photoId)
    {
        lock (_lock)
        {
            string file = SnapshotsFileFor(photoId);
            if (!File.Exists(file)) return null;
            try
            {
                var stack = JsonSerializer.Deserialize<PersistedSnapshotStack>(File.ReadAllText(file, Encoding.UTF8), JsonOpts);
                return stack is { Snapshots.Count: > 0 } ? stack : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public static GalleryPhoto ToGalleryPhoto(PersistedPhotoRecord record, int sortOrder)
    {
        string mpLabel = record.Megapixels >= 1f
            ? $"{record.Megapixels.ToString("0.0", CultureInfo.InvariantCulture)}MP"
            : $"{record.Width}×{record.Height}";

        return new GalleryPhoto(
            Id: record.Id,
            FileName: record.FileName,
            FormatBadge: record.FormatBadge,
            ResolutionLabel: mpLabel,
            RelativeDate: FormatRelativeTime(record.LastEditedEpochMs),
            Megapixels: record.Megapixels,
            SortOrder: sortOrder,
            Width: record.Width,
            Height: record.Height,
            ExifSummary: record.ExifSummary,
            FilePath: record.FilePath,
            ContentDescription: record.FileName);
    }

    private static string FormatRelativeTime(long epochMs)
    {
        if (epochMs <= 0) return "Recent";
        long deltaMinutes = Math.Max(0, (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - epochMs) / 60_000);
        return deltaMinutes switch
        {
            < 2 => "Just now",
            < 60 => $"{deltaMinutes}m ago",
            < 24 * 60 => $"{deltaMinutes / 60}h ago",
            < 7 * 24 * 60 => $"{deltaMinutes / (24 * 60)}d ago",
            _ => $"{deltaMinutes / (7 * 24 * 60)}w ago"
        };
    }

    private static void WriteAtomically(string target, string content)
    {
        string? dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = target + ".tmp";
        File.WriteAllText(tmp, content, Encoding.UTF8);
        File.Move(tmp, target, overwrite: true);
    }
}

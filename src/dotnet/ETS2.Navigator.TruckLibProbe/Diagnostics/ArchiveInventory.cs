using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using TruckLib.HashFs;

namespace ETS2.Navigator.TruckLibProbe.Diagnostics;

internal static class ArchiveInventory
{
    private static readonly HashSet<string> SectorExtensions = new(
        new[] { ".base", ".data", ".desc", ".aux", ".snd", ".layer" },
        StringComparer.OrdinalIgnoreCase);

    public static int Run(string gameDirectory)
    {
        if (!Directory.Exists(gameDirectory))
        {
            Console.Error.WriteLine($"[ArchiveAudit] Папка игры не найдена: {gameDirectory}");
            return 2;
        }

        var archivePaths = Directory
            .EnumerateFiles(gameDirectory, "*.scs", SearchOption.TopDirectoryOnly)
            .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (archivePaths.Length == 0)
        {
            Console.Error.WriteLine($"[ArchiveAudit] В папке нет файлов *.scs: {gameDirectory}");
            return 2;
        }

        Console.WriteLine($"[ArchiveAudit] Каталог игры: {gameDirectory}");
        Console.WriteLine($"[ArchiveAudit] Найдено архивов: {archivePaths.Length}");

        var archives = new List<ArchiveRecord>(archivePaths.Length);
        var errors = new List<string>();

        foreach (var archivePath in archivePaths)
        {
            var archiveName = Path.GetFileName(archivePath) ?? archivePath;

            try
            {
                using var reader = HashFsReader.Open(archivePath);

                var mbdType = reader.EntryExists("/map/europe.mbd");
                var europeDirectoryType = reader.EntryExists("/map/europe");

                var sectorFiles = new List<string>();
                string listingStatus;

                if (europeDirectoryType == EntryType.Directory)
                {
                    try
                    {
                        var listing = reader.GetDirectoryListing(
                            "/map/europe",
                            filesOnly: true,
                            returnAbsolute: true);

                        sectorFiles = listing.Files
                            .Where(path => SectorExtensions.Contains(GetExtension(path)))
                            .Select(NormalizeArchivePath)
                            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                            .ToList();

                        listingStatus = "available";
                    }
                    catch (Exception ex)
                    {
                        listingStatus = "failed";
                        errors.Add($"{archiveName}: не удалось прочитать /map/europe: {ex.Message}");
                    }
                }
                else if (europeDirectoryType == EntryType.NotFound)
                {
                    listingStatus = mbdType == EntryType.File
                        ? "europe_directory_not_found"
                        : "no_europe_directory_entry";
                }
                else
                {
                    listingStatus = "europe_path_is_not_directory";
                }

                archives.Add(new ArchiveRecord(
                    Archive: archiveName,
                    HashFsVersion: reader.Version,
                    HasEuropeMbd: mbdType == EntryType.File,
                    EuropeDirectoryEntry: europeDirectoryType.ToString(),
                    DirectoryListingStatus: listingStatus,
                    BaseFiles: CountExtension(sectorFiles, ".base"),
                    DataFiles: CountExtension(sectorFiles, ".data"),
                    DescFiles: CountExtension(sectorFiles, ".desc"),
                    AuxFiles: CountExtension(sectorFiles, ".aux"),
                    SndFiles: CountExtension(sectorFiles, ".snd"),
                    LayerFiles: CountExtension(sectorFiles, ".layer"),
                    SectorFiles: sectorFiles));
            }
            catch (Exception ex)
            {
                errors.Add($"{archiveName}: {ex.GetType().Name}: {ex.Message}");
                archives.Add(new ArchiveRecord(
                    Archive: archiveName,
                    HashFsVersion: null,
                    HasEuropeMbd: false,
                    EuropeDirectoryEntry: "not_checked",
                    DirectoryListingStatus: "archive_open_failed",
                    BaseFiles: 0,
                    DataFiles: 0,
                    DescFiles: 0,
                    AuxFiles: 0,
                    SndFiles: 0,
                    LayerFiles: 0,
                    SectorFiles: new List<string>()));
            }
        }

        var duplicatePaths = archives
            .SelectMany(archive => archive.SectorFiles.Select(path => new
            {
                Path = path,
                Archive = archive.Archive
            }))
            .GroupBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(item => item.Archive)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new DuplicateArchivePath(
                Path: group.Key,
                Archives: group.Select(item => item.Archive)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList()))
            .ToList();

        var report = new ArchiveInventoryReport(
            CreatedUtc: DateTimeOffset.UtcNow,
            GameDirectory: gameDirectory,
            ArchivesDiscovered: archivePaths.Length,
            ArchivesOpened: archives.Count(archive =>
                archive.DirectoryListingStatus != "archive_open_failed"),
            ArchivesWithMapEntries: archives.Count(archive =>
                archive.HasEuropeMbd
                || archive.EuropeDirectoryEntry == EntryType.Directory.ToString()
                || archive.SectorFiles.Count > 0),
            ArchivesWithEuropeListing: archives.Count(archive =>
                archive.DirectoryListingStatus == "available"),
            ArchivesWithoutEuropeListing: archives.Count(archive =>
                archive.DirectoryListingStatus != "available"),
            DuplicateSectorPaths: duplicatePaths,
            Archives: archives,
            Errors: errors);

        var outputDirectory = Path.Combine("output");
        Directory.CreateDirectory(outputDirectory);

        var outputPath = Path.Combine(outputDirectory, "archive_inventory.json");
        var json = JsonSerializer.Serialize(
            report,
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(outputPath, json);

        Console.WriteLine($"[ArchiveAudit] Открыто архивов: {report.ArchivesOpened}/{report.ArchivesDiscovered}");
        Console.WriteLine($"[ArchiveAudit] Архивов с записями карты: {report.ArchivesWithMapEntries}");
        Console.WriteLine($"[ArchiveAudit] Доступно списков /map/europe: {report.ArchivesWithEuropeListing}");
        Console.WriteLine($"[ArchiveAudit] Совпадающих путей файлов между архивами: {report.DuplicateSectorPaths.Count}");
        Console.WriteLine($"[ArchiveAudit] Ошибок: {report.Errors.Count}");
        Console.WriteLine($"[ArchiveAudit] JSON: {outputPath}");

        return errors.Count == 0 ? 0 : 1;
    }

    private static int CountExtension(IEnumerable<string> paths, string extension)
    {
        return paths.Count(path =>
            string.Equals(
                GetExtension(path),
                extension,
                StringComparison.OrdinalIgnoreCase));
    }

    private static string GetExtension(string path)
    {
        return Path.GetExtension(path) ?? string.Empty;
    }

    private static string NormalizeArchivePath(string path)
    {
        return "/" + path.Replace('\\', '/').TrimStart('/');
    }

    private sealed record ArchiveInventoryReport(
        DateTimeOffset CreatedUtc,
        string GameDirectory,
        int ArchivesDiscovered,
        int ArchivesOpened,
        int ArchivesWithMapEntries,
        int ArchivesWithEuropeListing,
        int ArchivesWithoutEuropeListing,
        List<DuplicateArchivePath> DuplicateSectorPaths,
        List<ArchiveRecord> Archives,
        List<string> Errors);

    private sealed record ArchiveRecord(
        string Archive,
        ushort? HashFsVersion,
        bool HasEuropeMbd,
        string EuropeDirectoryEntry,
        string DirectoryListingStatus,
        int BaseFiles,
        int DataFiles,
        int DescFiles,
        int AuxFiles,
        int SndFiles,
        int LayerFiles,
        List<string> SectorFiles);

    private sealed record DuplicateArchivePath(
        string Path,
        List<string> Archives);
}

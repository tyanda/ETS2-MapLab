using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using TruckLib;
using TruckLib.HashFs;
using TruckLib.ScsMap;

namespace ETS2.Navigator.TruckLibProbe.Diagnostics;

internal static class ArchiveMapProbe
{
    private static readonly string[] SectorExtensions =
        [".base", ".data", ".desc", ".aux", ".snd", ".layer"];

    public static int Run(string gameDirectory)
    {
        if (!Directory.Exists(gameDirectory))
        {
            Console.Error.WriteLine($"[ArchiveMapProbe] Папка игры не найдена: {gameDirectory}");
            return 2;
        }

        var archivePaths = Directory
            .EnumerateFiles(gameDirectory, "*.scs", SearchOption.TopDirectoryOnly)
            .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (archivePaths.Length == 0)
        {
            Console.Error.WriteLine($"[ArchiveMapProbe] Архивы *.scs не найдены: {gameDirectory}");
            return 2;
        }

        var mapReaders = new List<IHashFsReader>();
        var archiveNames = new List<string>();
        var errors = new List<string>();

        try
        {
            Console.WriteLine($"[ArchiveMapProbe] Проверка {archivePaths.Length} архивов...");

            foreach (var archivePath in archivePaths)
            {
                IHashFsReader? reader = null;
                bool retained = false;
                string archiveName = Path.GetFileName(archivePath) ?? archivePath;

                try
                {
                    reader = HashFsReader.Open(archivePath);

                    if (reader.EntryExists("/map/europe") != EntryType.Directory)
                    {
                        continue;
                    }

                    // A directory entry alone is not enough: AssetLoader.GetFiles
                    // needs a usable directory listing from each participating archive.
                    reader.GetDirectoryListing(
                        "/map/europe",
                        filesOnly: true,
                        returnAbsolute: true);

                    mapReaders.Add(reader);
                    archiveNames.Add(archiveName);
                    retained = true;
                }
                catch (Exception ex)
                {
                    errors.Add($"{archiveName}: {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    if (!retained)
                    {
                        reader?.Dispose();
                    }
                }
            }

            if (errors.Count > 0)
            {
                Console.Error.WriteLine(
                    $"[ArchiveMapProbe] Аудит источников неполный: {errors.Count} ошибок открытия/перечисления.");
                foreach (var error in errors)
                {
                    Console.Error.WriteLine($"[ArchiveMapProbe] {error}");
                }

                return 1;
            }

            if (mapReaders.Count == 0)
            {
                Console.Error.WriteLine("[ArchiveMapProbe] Не найдено архивов с /map/europe.");
                return 1;
            }

            Console.WriteLine($"[ArchiveMapProbe] Архивов с /map/europe: {mapReaders.Count}");
            foreach (var archiveName in archiveNames)
            {
                Console.WriteLine($"[ArchiveMapProbe]   - {archiveName}");
            }

            // AssetLoader queries file systems in array order. The previous archive
            // inventory found no duplicate sector-file paths between these archives,
            // so this order does not change the sector files selected for this run.
            var fileSystems = mapReaders
                .Cast<IFileSystem>()
                .ToArray();
            var assetLoader = new AssetLoader(fileSystems);

            if (!assetLoader.FileExists("/map/europe.mbd"))
            {
                Console.Error.WriteLine("[ArchiveMapProbe] /map/europe.mbd не найден в объединённом источнике.");
                return 1;
            }

            var allFiles = assetLoader.GetFiles("/map/europe")
                .Select(NormalizeArchivePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var sectorFileCounts = SectorExtensions.ToDictionary(
                extension => extension,
                extension => allFiles.Count(path =>
                    string.Equals(GetExtension(path), extension, StringComparison.OrdinalIgnoreCase)),
                StringComparer.OrdinalIgnoreCase);

            var fileSet = new HashSet<string>(
                allFiles,
                StringComparer.OrdinalIgnoreCase);

            var baseFiles = allFiles
                .Where(path => string.Equals(
                    GetExtension(path), ".base", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var missingData = FindMissingSidecars(baseFiles, fileSet, ".data");
            var missingAux = FindMissingSidecars(baseFiles, fileSet, ".aux");
            var missingDesc = FindMissingSidecars(baseFiles, fileSet, ".desc");

            Console.WriteLine(
                $"[ArchiveMapProbe] Объединённые файлы: base={sectorFileCounts[".base"]}, " +
                $"data={sectorFileCounts[".data"]}, aux={sectorFileCounts[".aux"]}, " +
                $"desc={sectorFileCounts[".desc"]}, snd={sectorFileCounts[".snd"]}, " +
                $"layer={sectorFileCounts[".layer"]}");
            Console.WriteLine(
                $"[ArchiveMapProbe] Отсутствующие sidecar: data={missingData.Count}, " +
                $"aux={missingAux.Count}, desc={missingDesc.Count}");

            if (missingData.Count > 0 || missingAux.Count > 0 || missingDesc.Count > 0)
            {
                Console.Error.WriteLine(
                    "[ArchiveMapProbe] Загрузка остановлена: отсутствуют обязательные .data, .aux или .desc для некоторых .base.");
                return 1;
            }

            var sectors = baseFiles
                .Select(Sector.SectorCoordsFromSectorFilePath)
                .Distinct()
                .OrderBy(sector => sector.X)
                .ThenBy(sector => sector.Z)
                .ToArray();

            if (sectors.Length == 0)
            {
                Console.Error.WriteLine("[ArchiveMapProbe] Не найдено ни одного .base сектора в объединённом источнике.");
                return 1;
            }

            Console.WriteLine($"[ArchiveMapProbe] Загружаем секторов: {sectors.Length}");

            uint mapFormatVersion;
            using (var stream = assetLoader.Open("/map/europe.mbd"))
            using (var binaryReader = new BinaryReader(stream))
            {
                var header = new Header();
                header.Deserialize(binaryReader);
                mapFormatVersion = header.CoreMapVersion;
            }

            var map = Map.Open("/map/europe.mbd", assetLoader, sectors);
            var nodes = map.Nodes.Values.ToArray();
            var items = map.MapItems.Values.ToArray();
            var roads = items.OfType<Road>().Count();
            var prefabs = items.OfType<Prefab>().Count();

            var unresolved = new List<UnresolvedItemReference>();

            foreach (var node in nodes)
            {
                CheckReference(node.BackwardItem, node.Uid, "BackwardItem", map, unresolved);
                CheckReference(node.ForwardItem, node.Uid, "ForwardItem", map, unresolved);
            }

            var report = new ArchiveMapProbeReport(
                CreatedUtc: DateTimeOffset.UtcNow,
                GameDirectory: gameDirectory,
                Archives: archiveNames,
                MapFormatVersion: mapFormatVersion,
                SectorFiles: sectorFileCounts,
                RequestedSectors: sectors.Length,
                LoadedSectors: map.Sectors.Count,
                NodeCount: nodes.Length,
                MapItemCount: items.Length,
                RoadCount: roads,
                PrefabCount: prefabs,
                MissingDataSidecars: missingData,
                MissingAuxSidecars: missingAux,
                MissingDescSidecars: missingDesc,
                UnresolvedReferenceCount: unresolved.Count,
                MissingItemUidCount: unresolved.Count(reference =>
                    reference.Classification == "missing_item_uid"),
                ItemInstanceMismatchCount: unresolved.Count(reference =>
                    reference.Classification == "item_instance_mismatch"),
                UniqueMissingUidCount: unresolved
                    .Where(reference => reference.Classification == "missing_item_uid")
                    .Select(reference => reference.MissingUid)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count(),
                BackwardItemUnresolved: unresolved.Count(reference => reference.Field == "BackwardItem"),
                ForwardItemUnresolved: unresolved.Count(reference => reference.Field == "ForwardItem"),
                SampleUnresolvedReferences: unresolved.Take(100).ToList());

            var outputDirectory = "output";
            Directory.CreateDirectory(outputDirectory);
            var outputPath = Path.Combine(outputDirectory, "archive_map_probe.json");
            File.WriteAllText(
                outputPath,
                JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

            Console.WriteLine($"[ArchiveMapProbe] Формат карты: {mapFormatVersion}");
            Console.WriteLine(
                $"[ArchiveMapProbe] Загружено секторов: {map.Sectors.Count}/{sectors.Length}");
            Console.WriteLine(
                $"[ArchiveMapProbe] Nodes={nodes.Length}, MapItems={items.Length}, Roads={roads}, Prefabs={prefabs}");
            Console.WriteLine(
                $"[ArchiveMapProbe] Unresolved={report.UnresolvedReferenceCount}, " +
                $"missing UID={report.MissingItemUidCount}, " +
                $"unique missing UID={report.UniqueMissingUidCount}, " +
                $"instance mismatch={report.ItemInstanceMismatchCount}, " +
                $"BackwardItem={report.BackwardItemUnresolved}, ForwardItem={report.ForwardItemUnresolved}");
            Console.WriteLine($"[ArchiveMapProbe] JSON: {outputPath}");

            return map.Sectors.Count == sectors.Length ? 0 : 1;
        }
        finally
        {
            foreach (var reader in mapReaders)
            {
                reader.Dispose();
            }
        }
    }

    private static void CheckReference(
        IMapObject? reference,
        ulong ownerUid,
        string field,
        Map map,
        List<UnresolvedItemReference> unresolved)
    {
        if (reference is null)
        {
            return;
        }

        if (!map.MapItems.TryGetValue(reference.Uid, out var canonicalItem))
        {
            unresolved.Add(new UnresolvedItemReference(
                OwnerUid: FormatUid(ownerUid),
                Field: field,
                MissingUid: FormatUid(reference.Uid),
                Classification: "missing_item_uid"));
            return;
        }

        if (!ReferenceEquals(reference, canonicalItem))
        {
            unresolved.Add(new UnresolvedItemReference(
                OwnerUid: FormatUid(ownerUid),
                Field: field,
                MissingUid: FormatUid(reference.Uid),
                Classification: "item_instance_mismatch"));
        }
    }

    private static List<string> FindMissingSidecars(
        IEnumerable<string> baseFiles,
        HashSet<string> files,
        string extension)
    {
        return baseFiles
            .Select(path => ChangeExtension(path, extension))
            .Where(path => !files.Contains(path))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string GetExtension(string path)
    {
        return Path.GetExtension(path) ?? string.Empty;
    }

    private static string ChangeExtension(string path, string extension)
    {
        int extensionIndex = path.LastIndexOf('.');
        int separatorIndex = path.LastIndexOf('/');

        return extensionIndex > separatorIndex
            ? path[..extensionIndex] + extension
            : path + extension;
    }

    private static string NormalizeArchivePath(string path)
    {
        return "/" + path.Replace('\\', '/').TrimStart('/');
    }

    private static string FormatUid(ulong uid) => $"0x{uid:X16}";

    private sealed record ArchiveMapProbeReport(
        DateTimeOffset CreatedUtc,
        string GameDirectory,
        List<string> Archives,
        uint MapFormatVersion,
        Dictionary<string, int> SectorFiles,
        int RequestedSectors,
        int LoadedSectors,
        int NodeCount,
        int MapItemCount,
        int RoadCount,
        int PrefabCount,
        List<string> MissingDataSidecars,
        List<string> MissingAuxSidecars,
        List<string> MissingDescSidecars,
        int UnresolvedReferenceCount,
        int MissingItemUidCount,
        int ItemInstanceMismatchCount,
        int UniqueMissingUidCount,
        int BackwardItemUnresolved,
        int ForwardItemUnresolved,
        List<UnresolvedItemReference> SampleUnresolvedReferences);

    private sealed record UnresolvedItemReference(
        string OwnerUid,
        string Field,
        string MissingUid,
        string Classification);
}

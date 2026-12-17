using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using TruckLib;
using TruckLib.ScsMap;
using ETS2.Navigator.TruckLibProbe.Diagnostics;
using ETS2.Navigator.Routing;
using System.Globalization;

namespace ETS2.Navigator.TruckLibProbe;

public class Program
{
    private const string MbdPath = @"D:\ETS2_MapLab\data\extracted\map\europe.mbd";

    private const string ClassNullRequiredReference = "null_required_reference";
    private const string ClassNotResolvedInLoadedCluster = "not_resolved_in_loaded_cluster";
    private const string ClassUnresolvedReferenceInstanceMismatch = "unresolved_reference_instance_mismatch";
    private const string ClassInconsistentLink = "inconsistent_link";

    private enum ReferenceStatus
    {
        Canonical,
        NullOptional,
        NullRequired,
        NotInCluster,
        InstanceMismatch
    }

    public static int Main(string[] args)
    {
        if (args.Length > 0
            && (string.Equals(args[0], "--help", StringComparison.OrdinalIgnoreCase)
                || string.Equals(args[0], "-h", StringComparison.OrdinalIgnoreCase)
                || string.Equals(args[0], "/?", StringComparison.OrdinalIgnoreCase)))
        {
            PrintUsage();
            return 0;
        }

        if (args.Length > 0
            && string.Equals(args[0], "--probe-archive-map-cluster", StringComparison.OrdinalIgnoreCase))
        {
            if (!ArchiveClusterRequestParser.TryParse(
                    args.Skip(1).ToArray(),
                    out var gameDirectory,
                    out var requestedCoordinates,
                    out var parseError))
            {
                Console.Error.WriteLine($"[ArchiveMapProbe] {parseError}");
                Console.Error.WriteLine(
                    "[ArchiveMapProbe] Использование: --probe-archive-map-cluster <ETS2 game directory> <x1> <z1> [<x2> <z2> ...]");
                return 2;
            }

            Console.WriteLine(
                $"[ArchiveMapProbe] Запрошен точный набор секторов: {string.Join(", ", requestedCoordinates.Select(c => $"({c.X}, {c.Z})"))}");
            return ArchiveMapProbe.Run(
                gameDirectory,
                requestedSectorCoordinates: requestedCoordinates);
        }
        if (args.Length > 0
            && string.Equals(args[0], "--audit-archives", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
            {
                Console.Error.WriteLine(
                    "[ArchiveAudit] Использование: ETS2.Navigator.TruckLibProbe --audit-archives <ETS2 game directory>");
                return 2;
            }

            return ArchiveInventory.Run(args[1]);
        }

        if (args.Length > 0
            && string.Equals(args[0], "--route-archive-map", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length is < 6 or > 7 || string.IsNullOrWhiteSpace(args[1]))
            {
                Console.Error.WriteLine(
                    "[Route] Usage: --route-archive-map <ETS2 game directory> <startX> <startZ> <destinationX> <destinationZ> [maxSnapDistanceMeters]");
                return 2;
            }

            if (!double.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var startX)
                || !double.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var startZ)
                || !double.TryParse(args[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var destinationX)
                || !double.TryParse(args[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var destinationZ))
            {
                Console.Error.WriteLine("[Route] Coordinates must be numeric ETS2 world X/Z values.");
                return 2;
            }

            double maxSnapDistance = 250;
            if (args.Length == 7
                && (!double.TryParse(args[6], NumberStyles.Float, CultureInfo.InvariantCulture, out maxSnapDistance)
                    || !double.IsFinite(maxSnapDistance)
                    || maxSnapDistance <= 0))
            {
                Console.Error.WriteLine("[Route] maxSnapDistanceMeters must be a positive finite number.");
                return 2;
            }

            var request = new RouteRequest(
                new MapPoint(startX, startZ),
                new MapPoint(destinationX, destinationZ),
                maxSnapDistance);

            return ArchiveMapProbe.Run(args[1], request);
        }

        if (args.Length > 0
            && string.Equals(args[0], "--probe-archive-map", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
            {
                Console.Error.WriteLine(
                    "[ArchiveMapProbe] Использование: ETS2.Navigator.TruckLibProbe --probe-archive-map <ETS2 game directory>");
                return 2;
            }

            return ArchiveMapProbe.Run(args[1]);
        }

        Console.WriteLine($"[Probe] MBD path: {MbdPath}");

        // Keep diagnostic state outside try so fatal reports retain partial results.
        uint mapFormatVersion = 0;
        var discoveryWarnings = new List<string>();
        var unresolved = new List<UnresolvedRef>();
        int requestedSectors = 0;
        int loadedSectors = 0;
        int nodeCount = 0;
        int roadCount = 0;
        int prefabCount = 0;

        if (!File.Exists(MbdPath))
        {
            WriteFatalReport(
                $"Файл не найден: {MbdPath}",
                mapFormatVersion, discoveryWarnings,
                requestedSectors, loadedSectors, nodeCount, roadCount, prefabCount,
                unresolved);
            return 1;
        }

        try
        {
            // 1. Read map header.
            using (var fs = new FileStream(MbdPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(fs))
            {
                var header = new Header();
                header.Deserialize(reader);
                mapFormatVersion = header.CoreMapVersion;
            }

            Console.WriteLine($"[Probe] Header read. CoreMapVersion = {mapFormatVersion}");

            // 2. Discover sectors in the sibling "europe" directory.
            var mbdDirectory = Path.GetDirectoryName(MbdPath)
                ?? throw new InvalidOperationException("Не удалось получить директорию MBD.");

            var sectorsDirectory = Path.Combine(mbdDirectory, "europe");
            if (!Directory.Exists(sectorsDirectory))
            {
                WriteFatalReport(
                    $"Папка секторов не найдена: {sectorsDirectory}",
                    mapFormatVersion, discoveryWarnings,
                    requestedSectors, loadedSectors, nodeCount, roadCount, prefabCount,
                    unresolved);
                return 1;
            }

            Console.WriteLine($"[Probe] Sectors directory: {sectorsDirectory}");

            var allSectors = DiscoverSectors(sectorsDirectory, discoveryWarnings);
            if (allSectors.Length == 0)
            {
                WriteFatalReport(
                    "Не найдено ни одного сектора в папке europe.",
                    mapFormatVersion, discoveryWarnings,
                    requestedSectors, loadedSectors, nodeCount, roadCount, prefabCount,
                    unresolved);
                return 1;
            }

            Console.WriteLine($"[Probe] Обнаружено секторов: {allSectors.Length}");

            // 3. Select either all discovered sectors or the deterministic 3x3 cluster.
            bool loadAllSectors = args.Any(arg =>
                string.Equals(arg, "--all-sectors", StringComparison.OrdinalIgnoreCase));

            var selectedSectors = (loadAllSectors
                    ? allSectors.AsEnumerable()
                    : allSectors.Where(s => Math.Abs(s.X) <= 1 && Math.Abs(s.Z) <= 1))
                .OrderBy(s => s.X)
                .ThenBy(s => s.Z)
                .ToArray();

            Console.WriteLine(
                $"[Probe] Режим загрузки: {(loadAllSectors ? "all sectors" : "3x3 cluster")}");

            if (selectedSectors.Length == 0)
            {
                WriteFatalReport(
                    "Центральный сектор (0, 0) и его соседи не найдены.",
                    mapFormatVersion, discoveryWarnings,
                    requestedSectors, loadedSectors, nodeCount, roadCount, prefabCount,
                    unresolved);
                return 1;
            }

            if (!selectedSectors.Any(s => s.X == 0 && s.Z == 0))
            {
                WriteFatalReport(
                    "Центральный сектор (0, 0) отсутствует в списке доступных секторов.",
                    mapFormatVersion, discoveryWarnings,
                    requestedSectors, loadedSectors, nodeCount, roadCount, prefabCount,
                    unresolved);
                return 1;
            }

            requestedSectors = selectedSectors.Length;
            Console.WriteLine($"[Probe] Выбрано секторов: {requestedSectors}");

            foreach (var sector in selectedSectors)
            {
                Console.WriteLine($"[Probe]   - ({sector.X}, {sector.Z})");
            }

            // 4. Load map data.
            var map = Map.Open(MbdPath, selectedSectors);
            loadedSectors = map.Sectors.Count;
            Console.WriteLine($"[Probe] Загружено секторов: {loadedSectors}");

            if (loadedSectors != selectedSectors.Length)
            {
                WriteFatalReport(
                    $"Количество загруженных секторов ({loadedSectors}) не совпадает с запрошенным ({requestedSectors}).",
                    mapFormatVersion, discoveryWarnings,
                    requestedSectors, loadedSectors, nodeCount, roadCount, prefabCount,
                    unresolved);
                return 1;
            }

            var nodes = map.Nodes.Values.ToList();
            var allItems = map.MapItems.Values.ToList();
            var roads = allItems.OfType<Road>().ToList();
            var prefabs = allItems.OfType<Prefab>().ToList();

            nodeCount = nodes.Count;
            roadCount = roads.Count;
            prefabCount = prefabs.Count;

            Console.WriteLine($"[Probe] Nodes={nodeCount}, Roads={roadCount}, Prefabs={prefabCount}");

            // 5a. Road -> Node references and reverse Node -> Road topology.
            foreach (var road in roads)
            {
                string roadUid = FormatUid(road.Uid);

                var backwardStatus = CheckNodeReference(
                    road.Node, roadUid, nameof(Road), "Node",
                    map, isRequired: true, unresolved);

                var forwardStatus = CheckNodeReference(
                    road.ForwardNode, roadUid, nameof(Road), "ForwardNode",
                    map, isRequired: true, unresolved);

                // Road.Node must be referenced by backwardNode.ForwardItem.
                if (backwardStatus == ReferenceStatus.Canonical && road.Node is not null)
                {
                    var backwardNode = map.Nodes[road.Node.Uid];
                    CheckBidirectionalLink(
                        backwardNode.ForwardItem, road,
                        FormatUid(backwardNode.Uid), nameof(Node), "ForwardItem",
                        unresolved);
                }

                // Road.ForwardNode must be referenced by forwardNode.BackwardItem.
                if (forwardStatus == ReferenceStatus.Canonical && road.ForwardNode is not null)
                {
                    var forwardNode = map.Nodes[road.ForwardNode.Uid];
                    CheckBidirectionalLink(
                        forwardNode.BackwardItem, road,
                        FormatUid(forwardNode.Uid), nameof(Node), "BackwardItem",
                        unresolved);
                }
            }

            // 5b. Prefab node references are required.
            foreach (var prefab in prefabs)
            {
                string prefabUid = FormatUid(prefab.Uid);

                if (prefab.Nodes is null)
                {
                    unresolved.Add(new UnresolvedRef(
                        prefabUid, nameof(Prefab), "Nodes", null,
                        "Nodes collection is null",
                        ClassNullRequiredReference));
                    continue;
                }

                for (int i = 0; i < prefab.Nodes.Count; i++)
                {
                    CheckNodeReference(
                        prefab.Nodes[i], prefabUid, nameof(Prefab), $"Nodes[{i}]",
                        map, isRequired: true, unresolved);
                }
            }

            // 5c. Node item references may legitimately be null at chain boundaries.
            foreach (var node in nodes)
            {
                string nodeUid = FormatUid(node.Uid);

                CheckItemReference(
                    node.BackwardItem, nodeUid, nameof(Node), "BackwardItem",
                    map, isRequired: false, unresolved);

                CheckItemReference(
                    node.ForwardItem, nodeUid, nameof(Node), "ForwardItem",
                    map, isRequired: false, unresolved);
            }

            // 6. Build a single summary from all accumulated diagnostics.
            var summary = CreateSummary(unresolved);

            Console.WriteLine($"[Probe] Неразрешённых ссылок: {summary.Total}");
            Console.WriteLine($"[Probe]   - {ClassNullRequiredReference}: {summary.NullRequiredReference}");
            Console.WriteLine($"[Probe]   - {ClassNotResolvedInLoadedCluster}: {summary.NotResolvedInLoadedCluster}");
            Console.WriteLine($"[Probe]   - {ClassUnresolvedReferenceInstanceMismatch}: {summary.UnresolvedReferenceInstanceMismatch}");
            Console.WriteLine($"[Probe]   - {ClassInconsistentLink}: {summary.InconsistentLink}");
            Console.WriteLine($"[Probe] Предупреждений при обнаружении секторов: {discoveryWarnings.Count}");

            // 7. Keep execution and integrity status separate.
            string integrityStatus = DetermineIntegrityStatus(summary, discoveryWarnings);

            var sampleRoads = roads.Take(50).Select(road => new RoadDiagnostic(
                Uid: FormatUid(road.Uid),
                BackwardNode: road.Node is not null ? FormatUid(road.Node.Uid) : null,
                ForwardNode: road.ForwardNode is not null ? FormatUid(road.ForwardNode.Uid) : null,
                Length: road.Length,
                RoadType: road.RoadType.ToString()
            )).ToList();

            var report = new MapDiagnosticReport(
                ExecutionStatus: "success",
                IntegrityStatus: integrityStatus,
                FatalError: null,
                MapFormatVersion: mapFormatVersion,
                RequestedSectors: requestedSectors,
                LoadedSectors: loadedSectors,
                NodeCount: nodeCount,
                RoadCount: roadCount,
                PrefabCount: prefabCount,
                UnresolvedReferences: unresolved,
                DiscoveryWarnings: discoveryWarnings,
                SampleRoads: sampleRoads,
                Summary: summary);

            WriteReport(report);
            Console.WriteLine($"[Probe] УСПЕХ. Execution: success. Integrity: {integrityStatus}");
            return 0;
        }
        catch (Exception ex)
        {
            WriteFatalReport(
                $"Критическая ошибка: {ex.Message}\n{ex.StackTrace}",
                mapFormatVersion, discoveryWarnings,
                requestedSectors, loadedSectors, nodeCount, roadCount, prefabCount,
                unresolved);
            return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("ETS2.Navigator.TruckLibProbe");
        Console.WriteLine("  --help");
        Console.WriteLine("  --audit-archives <ETS2 game directory>");
        Console.WriteLine("  --probe-archive-map <ETS2 game directory>");
        Console.WriteLine("  --probe-archive-map-cluster <ETS2 game directory> <x1> <z1> [<x2> <z2> ...]");
        Console.WriteLine("  --route-archive-map <ETS2 game directory> <startX> <startZ> <destinationX> <destinationZ> [maxSnapDistanceMeters]");
    }

    private static ReferenceStatus CheckNodeReference(
        INode? reference,
        string ownerUid,
        string ownerType,
        string field,
        Map map,
        bool isRequired,
        List<UnresolvedRef> unresolved)
    {
        if (reference is null)
        {
            if (isRequired)
            {
                unresolved.Add(new UnresolvedRef(
                    ownerUid, ownerType, field, null,
                    "mandatory Node reference is null",
                    ClassNullRequiredReference));
                return ReferenceStatus.NullRequired;
            }

            return ReferenceStatus.NullOptional;
        }

        if (!map.Nodes.TryGetValue(reference.Uid, out var canonicalNode))
        {
            unresolved.Add(new UnresolvedRef(
                ownerUid, ownerType, field,
                FormatUid(reference.Uid),
                "Node UID not present in loaded cluster",
                ClassNotResolvedInLoadedCluster));
            return ReferenceStatus.NotInCluster;
        }

        if (!ReferenceEquals(reference, canonicalNode))
        {
            unresolved.Add(new UnresolvedRef(
                ownerUid, ownerType, field,
                FormatUid(reference.Uid),
                "Node UID is present in cluster but reference is not the canonical instance",
                ClassUnresolvedReferenceInstanceMismatch));
            return ReferenceStatus.InstanceMismatch;
        }

        return ReferenceStatus.Canonical;
    }

    private static ReferenceStatus CheckItemReference(
        IMapObject? reference,
        string ownerUid,
        string ownerType,
        string field,
        Map map,
        bool isRequired,
        List<UnresolvedRef> unresolved)
    {
        if (reference is null)
        {
            if (isRequired)
            {
                unresolved.Add(new UnresolvedRef(
                    ownerUid, ownerType, field, null,
                    "mandatory MapItem reference is null",
                    ClassNullRequiredReference));
                return ReferenceStatus.NullRequired;
            }

            return ReferenceStatus.NullOptional;
        }

        if (!map.MapItems.TryGetValue(reference.Uid, out var canonicalItem))
        {
            unresolved.Add(new UnresolvedRef(
                ownerUid, ownerType, field,
                FormatUid(reference.Uid),
                "MapItem UID not present in loaded cluster",
                ClassNotResolvedInLoadedCluster));
            return ReferenceStatus.NotInCluster;
        }

        if (!ReferenceEquals(reference, canonicalItem))
        {
            unresolved.Add(new UnresolvedRef(
                ownerUid, ownerType, field,
                FormatUid(reference.Uid),
                "MapItem UID is present in cluster but reference is not the canonical instance",
                ClassUnresolvedReferenceInstanceMismatch));
            return ReferenceStatus.InstanceMismatch;
        }

        return ReferenceStatus.Canonical;
    }

    private static void CheckBidirectionalLink(
        IMapObject? linkedItem,
        Road expectedRoad,
        string ownerUid,
        string ownerType,
        string field,
        List<UnresolvedRef> unresolved)
    {
        if (linkedItem is null)
        {
            unresolved.Add(new UnresolvedRef(
                ownerUid, ownerType, field,
                FormatUid(expectedRoad.Uid),
                $"expected {ownerType}.{field} to reference Road {FormatUid(expectedRoad.Uid)}, got null",
                ClassInconsistentLink));
            return;
        }

        // A different UID proves that the endpoint points to another map item.
        if (linkedItem.Uid != expectedRoad.Uid)
        {
            unresolved.Add(new UnresolvedRef(
                ownerUid, ownerType, field,
                FormatUid(expectedRoad.Uid),
                $"linked item UID {FormatUid(linkedItem.Uid)} does not match expected Road UID {FormatUid(expectedRoad.Uid)}",
                ClassInconsistentLink));
            return;
        }

        // Same UID but a different instance is recorded once by the general
        // CheckItemReference pass as unresolved_reference_instance_mismatch.
        if (!ReferenceEquals(linkedItem, expectedRoad))
        {
            return;
        }

        // Matching UID and canonical object instance: reverse link is valid.
    }

    private static UnresolvedSummary CreateSummary(List<UnresolvedRef> unresolved)
    {
        return new UnresolvedSummary(
            NullRequiredReference: unresolved.Count(u => u.Classification == ClassNullRequiredReference),
            NotResolvedInLoadedCluster: unresolved.Count(u => u.Classification == ClassNotResolvedInLoadedCluster),
            UnresolvedReferenceInstanceMismatch: unresolved.Count(u => u.Classification == ClassUnresolvedReferenceInstanceMismatch),
            InconsistentLink: unresolved.Count(u => u.Classification == ClassInconsistentLink),
            Total: unresolved.Count);
    }

    private static string DetermineIntegrityStatus(
        UnresolvedSummary summary,
        List<string> discoveryWarnings)
    {
        if (summary.NullRequiredReference > 0
            || summary.InconsistentLink > 0
            || summary.UnresolvedReferenceInstanceMismatch > 0)
        {
            return "degraded";
        }

        if (summary.NotResolvedInLoadedCluster > 0 || discoveryWarnings.Count > 0)
        {
            return "partial";
        }

        return "clean";
    }

    private static void WriteFatalReport(
        string message,
        uint mapFormatVersion = 0,
        List<string>? discoveryWarnings = null,
        int requestedSectors = 0,
        int loadedSectors = 0,
        int nodeCount = 0,
        int roadCount = 0,
        int prefabCount = 0,
        List<UnresolvedRef>? unresolvedReferences = null)
    {
        Console.Error.WriteLine($"[Probe] КРИТИЧЕСКАЯ ОШИБКА: {message}");

        var retainedDiagnostics = unresolvedReferences ?? new List<UnresolvedRef>();
        var report = new MapDiagnosticReport(
            ExecutionStatus: "failed",
            IntegrityStatus: "unknown",
            FatalError: message,
            MapFormatVersion: mapFormatVersion,
            RequestedSectors: requestedSectors,
            LoadedSectors: loadedSectors,
            NodeCount: nodeCount,
            RoadCount: roadCount,
            PrefabCount: prefabCount,
            UnresolvedReferences: retainedDiagnostics,
            DiscoveryWarnings: discoveryWarnings ?? new List<string>(),
            SampleRoads: new List<RoadDiagnostic>(),
            Summary: CreateSummary(retainedDiagnostics));

        WriteReport(report);
    }

    private static void WriteReport(MapDiagnosticReport report)
    {
        var options = new JsonSerializerOptions { WriteIndented = true };
        string json = JsonSerializer.Serialize(report, options);

        string outputPath = Path.Combine("output", "probe_report.json");
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? "output");
        File.WriteAllText(outputPath, json);

        Console.WriteLine($"[Probe] Отчёт сохранён: {outputPath}");
    }

    private static SectorCoordinate[] DiscoverSectors(
        string directory,
        List<string> discoveryWarnings)
    {
        var sectors = new HashSet<SectorCoordinate>();

        string[] baseFiles;
        try
        {
            baseFiles = Directory.GetFiles(
                directory, "*.base", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex)
        {
            discoveryWarnings.Add(
                $"Не удалось прочитать каталог {directory}: {ex.Message}");
            return Array.Empty<SectorCoordinate>();
        }

        Console.WriteLine(
            $"[Probe] Найдено *.base файлов в {directory}: {baseFiles.Length}");

        foreach (var file in baseFiles)
        {
            try
            {
                sectors.Add(Sector.SectorCoordsFromSectorFilePath(file));
            }
            catch (Exception ex)
            {
                discoveryWarnings.Add(
                    $"Не удалось извлечь координаты из {Path.GetFileName(file)}: {ex.Message}");
            }
        }

        return sectors.ToArray();
    }

    private static string FormatUid(ulong uid) => $"0x{uid:X16}";
}

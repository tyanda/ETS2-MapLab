using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using TruckLib;
using TruckLib.HashFs;
using TruckLib.ScsMap;
using ETS2.Navigator.Routing;

namespace ETS2.Navigator.TruckLibProbe.Diagnostics;

internal static class ArchiveMapProbe
{
    private static readonly string[] SectorExtensions =
        [".base", ".data", ".desc", ".aux", ".snd", ".layer"];

    public static int Run(
        string gameDirectory,
        RouteRequest? routeRequest = null,
        IReadOnlyCollection<(int X, int Z)>? requestedSectorCoordinates = null)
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

        var allReaders = new List<IHashFsReader>();
        var mapReaders = new List<IHashFsReader>();
        var archiveNames = new List<string>();
        var archiveMapBaseFiles = new List<ArchiveMapBaseFile>();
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

                    bool containsMapDirectory =
                        reader.EntryExists("/map/europe") == EntryType.Directory;

                    if (containsMapDirectory)
                    {
                        // A directory entry alone is not enough: AssetLoader.GetFiles
                        // needs a usable directory listing from each participating archive.
                        var archiveDirectoryListing = reader.GetDirectoryListing(
                            "/map/europe",
                            filesOnly: true,
                            returnAbsolute: true);

                        archiveMapBaseFiles.AddRange(
                            archiveDirectoryListing.Files
                                .Select(NormalizeArchivePath)
                                .Where(path => string.Equals(
                                    GetExtension(path),
                                    ".base",
                                    StringComparison.OrdinalIgnoreCase))
                                .Select(path => new ArchiveMapBaseFile(archiveName, path)));
                    }

                    // Retain the archive only after all checks that can fail have passed.
                    // Definition and .ppd archives are included even without /map/europe.
                    allReaders.Add(reader);
                    retained = true;

                    if (containsMapDirectory)
                    {
                        mapReaders.Add(reader);
                        archiveNames.Add(archiveName);
                    }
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
                    $"[ArchiveMapProbe] Не удалось проверить {errors.Count} архивов. " +
                    "Продолжаем с доступными источниками; результат будет помечен как неполный.");
                foreach (var error in errors)
                {
                    Console.Error.WriteLine($"[ArchiveMapProbe] {error}");
                }
            }

            if (mapReaders.Count == 0)
            {
                const string error = "Не найдено ни одного доступного архива с /map/europe.";
                Console.Error.WriteLine($"[ArchiveMapProbe] {error}");
                WriteFailureReport(gameDirectory, archiveNames, errors, error);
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
            var fileSystems = allReaders
                .Cast<IFileSystem>()
                .ToArray();
            var assetLoader = new AssetLoader(fileSystems);

            if (!assetLoader.FileExists("/map/europe.mbd"))
            {
                const string error = "/map/europe.mbd не найден в объединённом источнике.";
                Console.Error.WriteLine($"[ArchiveMapProbe] {error}");
                WriteFailureReport(gameDirectory, archiveNames, errors, error);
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

            var parsedSectorFiles = new List<(string Path, SectorCoordinate Coordinate)>();
            var invalidSectorFiles = new List<InvalidSectorFile>();

            foreach (var baseFile in baseFiles)
            {
                try
                {
                    var coordinate = Sector.SectorCoordsFromSectorFilePath(baseFile);
                    var actualName = Path.GetFileNameWithoutExtension(baseFile);
                    var expectedName = Sector.SectorFileNameFromSectorCoords(coordinate);

                    if (!string.Equals(
                        actualName,
                        expectedName,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        throw new FormatException(
                            $"Expected canonical sector name '{expectedName}.base'.");
                    }

                    parsedSectorFiles.Add((baseFile, coordinate));
                }
                catch (Exception ex) when (ex is FormatException or ArgumentException)
                {
                    invalidSectorFiles.Add(new InvalidSectorFile(
                        Path: baseFile,
                        ExceptionType: ex.GetType().Name,
                        Message: ex.Message));
                }
            }

            invalidSectorFiles = invalidSectorFiles
                .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // AssetLoader exposes a merged view. Keep the source archive for each
            // .base path so duplicate paths and archive precedence remain visible.
            var discoveredBaseFiles = archiveMapBaseFiles
                .Select(DescribeArchiveMapBaseFile)
                .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file.Archive, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (invalidSectorFiles.Count > 0)
            {
                Console.Error.WriteLine(
                    $"[ArchiveMapProbe] Некорректных имён .base: {invalidSectorFiles.Count}. " +
                    "Эти файлы исключены из проверки sidecar и загрузки секторов.");
                foreach (var invalidFile in invalidSectorFiles.Take(20))
                {
                    Console.Error.WriteLine(
                        $"[ArchiveMapProbe]   {invalidFile.Path}: " +
                        $"{invalidFile.ExceptionType}: {invalidFile.Message}");
                }

                if (invalidSectorFiles.Count > 20)
                {
                    Console.Error.WriteLine(
                        $"[ArchiveMapProbe]   ... ещё {invalidSectorFiles.Count - 20} файлов; полный список в JSON.");
                }
            }

            var allSectors = parsedSectorFiles
                .Select(file => file.Coordinate)
                .Distinct()
                .OrderBy(sector => sector.X)
                .ThenBy(sector => sector.Z)
                .ToArray();

            var requestedCoordinateSet = requestedSectorCoordinates is null
                ? null
                : requestedSectorCoordinates.ToHashSet();

            var requestedSectorMatches = requestedCoordinateSet is null
                ? new List<RequestedSectorMatch>()
                : requestedCoordinateSet
                    .OrderBy(coordinate => coordinate.X)
                    .ThenBy(coordinate => coordinate.Z)
                    .Select(coordinate =>
                    {
                        var candidates = discoveredBaseFiles
                            .Where(file =>
                                file.CoordinateX == coordinate.X &&
                                file.CoordinateZ == coordinate.Z)
                            .ToList();

                        return new RequestedSectorMatch(
                            X: coordinate.X,
                            Z: coordinate.Z,
                            FoundAsCanonicalBaseFile: candidates.Any(file => file.IsCanonicalFileName == true),
                            CandidateFiles: candidates);
                    })
                    .ToList();

            if (requestedCoordinateSet is not null)
            {
                var discoveredCoordinateSet = allSectors
                    .Select(sector => (sector.X, sector.Z))
                    .ToHashSet();
                var missingRequested = requestedCoordinateSet
                    .Where(coordinate => !discoveredCoordinateSet.Contains(coordinate))
                    .OrderBy(coordinate => coordinate.X)
                    .ThenBy(coordinate => coordinate.Z)
                    .ToArray();

                if (missingRequested.Length > 0)
                {
                    var missingText = string.Join(", ", missingRequested.Select(
                        coordinate => $"({coordinate.X}, {coordinate.Z})"));
                    var error = $"Запрошенные сектора отсутствуют в архивах ETS2: {missingText}.";
                    Console.Error.WriteLine($"[ArchiveMapProbe] {error}");
                    Console.WriteLine(
                        $"[ArchiveMapProbe] Найдено файлов .base в архивах: {discoveredBaseFiles.Count}; " +
                        $"запрошенных координат: {requestedSectorMatches.Count}; " +
                        $"совпадений по каноническому имени: " +
                        $"{requestedSectorMatches.Count(match => match.FoundAsCanonicalBaseFile)}.");
                    WriteFailureReport(
                        gameDirectory,
                        archiveNames,
                        errors,
                        error,
                        invalidSectorFiles: invalidSectorFiles,
                        discoveredBaseFiles: discoveredBaseFiles,
                        requestedSectorMatches: requestedSectorMatches);
                    return 2;
                }
            }

            var sectors = requestedCoordinateSet is null
                ? allSectors
                : allSectors
                    .Where(sector => requestedCoordinateSet.Contains((sector.X, sector.Z)))
                    .OrderBy(sector => sector.X)
                    .ThenBy(sector => sector.Z)
                    .ToArray();

            var selectedCoordinateSet = sectors
                .Select(sector => (sector.X, sector.Z))
                .ToHashSet();

            var validBaseFiles = parsedSectorFiles
                .Where(file => selectedCoordinateSet.Contains((file.Coordinate.X, file.Coordinate.Z)))
                .Select(file => file.Path)
                .ToArray();

            Console.WriteLine(
                $"[ArchiveMapProbe] Объединённые файлы: base={sectorFileCounts[".base"]}, " +
                $"data={sectorFileCounts[".data"]}, aux={sectorFileCounts[".aux"]}, " +
                $"desc={sectorFileCounts[".desc"]}, snd={sectorFileCounts[".snd"]}, " +
                $"layer={sectorFileCounts[".layer"]}");

            if (sectors.Length == 0)
            {
                string error = requestedCoordinateSet is null
                    ? "Не найдено ни одного корректно именованного .base сектора."
                    : "Ни один из запрошенных секторов не найден.";
                Console.Error.WriteLine($"[ArchiveMapProbe] {error}");
                WriteFailureReport(
                    gameDirectory,
                    archiveNames,
                    errors,
                    error,
                    invalidSectorFiles: invalidSectorFiles,
                    discoveredBaseFiles: discoveredBaseFiles,
                    requestedSectorMatches: requestedSectorMatches);
                return 1;
            }

            var missingData = FindMissingSidecars(validBaseFiles, fileSet, ".data");
            var missingAux = FindMissingSidecars(validBaseFiles, fileSet, ".aux");
            var missingDesc = FindMissingSidecars(validBaseFiles, fileSet, ".desc");

            Console.WriteLine(
                $"[ArchiveMapProbe] Отсутствующие sidecar у корректных секторов: " +
                $"data={missingData.Count}, aux={missingAux.Count}, desc={missingDesc.Count}");

            if (missingData.Count > 0 || missingAux.Count > 0 || missingDesc.Count > 0)
            {
                const string error =
                    "Загрузка остановлена: отсутствуют обязательные .data, .aux или .desc для некоторых корректно распознанных .base.";
                Console.Error.WriteLine($"[ArchiveMapProbe] {error}");
                WriteFailureReport(
                    gameDirectory,
                    archiveNames,
                    errors,
                    error,
                    missingData,
                    missingAux,
                    missingDesc,
                    invalidSectorFiles,
                    discoveredBaseFiles,
                    requestedSectorMatches);
                return 1;
            }

            Console.WriteLine($"[ArchiveMapProbe] Всего обнаружено секторов: {allSectors.Length}");
            Console.WriteLine($"[ArchiveMapProbe] Выбрано для загрузки секторов: {sectors.Length}");
            foreach (var sector in sectors)
            {
                Console.WriteLine($"[ArchiveMapProbe]   - ({sector.X}, {sector.Z})");
            }

            uint mapFormatVersion;
            using (var stream = assetLoader.Open("/map/europe.mbd"))
            using (var binaryReader = new BinaryReader(stream))
            {
                var header = new TruckLib.ScsMap.Header();
                header.Deserialize(binaryReader);
                mapFormatVersion = header.CoreMapVersion;
            }

            var map = Map.Open("/map/europe.mbd", assetLoader, sectors);
            var nodes = map.Nodes.Values.ToArray();
            var items = map.MapItems.Values.ToArray();
            var roadItems = items.OfType<Road>().ToArray();
            var roads = roadItems.Length;
            var prefabs = items.OfType<Prefab>().Count();

            // Extract PPD curves and map their lane endpoints to physical prefab nodes.
            // These directed prefab-curve edges are compiled together with road edges.
            var prefabNavigation = PrefabNavigationProbe.Run(
                assetLoader,
                items.OfType<Prefab>(),
                "output");

            var roadDirectionCatalog = RoadDirectionCatalog.Load(assetLoader);
            var routeNodes = roadItems
                .SelectMany(road => new[] { road.Node, road.ForwardNode })
                .Where(node => node is not null)
                .Select(node => new NavigationNode(
                    node!.Uid,
                    node.Position.X,
                    node.Position.Z))
                .Concat(items.OfType<Prefab>()
                    .Where(prefab => prefab.Nodes is not null)
                    .SelectMany(prefab => prefab.Nodes!)
                    .Where(node => node is not null)
                    .Select(node => new NavigationNode(
                        node.Uid,
                        node.Position.X,
                        node.Position.Z)))
                .GroupBy(node => node.Uid)
                .Select(group => group.First())
                .ToArray();

            var routeRoads = roadItems.Select(road => new NavigationRoad(
                road.Uid,
                road.Node?.Uid,
                road.ForwardNode?.Uid,
                road.Length,
                road.RoadType.ToString(),
                road.GpsAvoid,
                roadDirectionCatalog.Resolve(road)));

            var graphBuild = NavigationGraphCompiler.Build(
                routeNodes,
                routeRoads,
                prefabNavigation.Connectors);
            var connectivity = GraphConnectivityAnalyzer.Analyze(graphBuild.Graph);
            string navigationGraphPath = string.Empty;

            var loadedSectorCoordinates = map.Sectors.Keys.ToHashSet();
            var failedSectors = sectors
                .Where(sector => !loadedSectorCoordinates.Contains(sector))
                .Select(sector => $"{Sector.SectorFileNameFromSectorCoords(sector)}.base")
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var loadedRequestedSectors = sectors.Length - failedSectors.Count;

            var unresolved = new List<MapReferenceDiagnostic>();

            // Road endpoints must resolve to canonical nodes, and each endpoint
            // must point back to the same road from the appropriate direction.
            foreach (var road in items.OfType<Road>())
            {
                var backwardStatus = CheckNodeReference(
                    road.Node, road.Uid, "Road.Node", map, unresolved);

                var forwardStatus = CheckNodeReference(
                    road.ForwardNode, road.Uid, "Road.ForwardNode", map, unresolved);

                // Road.Node must be referenced by backwardNode.ForwardItem.
                if (backwardStatus == ReferenceStatus.Canonical && road.Node is not null)
                {
                    var backwardNode = map.Nodes[road.Node.Uid];
                    CheckBidirectionalLink(
                        backwardNode.ForwardItem,
                        road,
                        backwardNode.Uid,
                        "Node.ForwardItem",
                        unresolved);
                }

                // Road.ForwardNode must be referenced by forwardNode.BackwardItem.
                if (forwardStatus == ReferenceStatus.Canonical && road.ForwardNode is not null)
                {
                    var forwardNode = map.Nodes[road.ForwardNode.Uid];
                    CheckBidirectionalLink(
                        forwardNode.BackwardItem,
                        road,
                        forwardNode.Uid,
                        "Node.BackwardItem",
                        unresolved);
                }
            }

            // Prefab node references are mandatory.
            foreach (var prefab in items.OfType<Prefab>())
            {
                if (prefab.Nodes is null)
                {
                    unresolved.Add(new MapReferenceDiagnostic(
                        OwnerUid: FormatUid(prefab.Uid),
                        Field: "Prefab.Nodes",
                        MissingUid: null,
                        Classification: "null_required_reference"));
                    continue;
                }

                for (int i = 0; i < prefab.Nodes.Count; i++)
                {
                    CheckNodeReference(
                        prefab.Nodes[i],
                        prefab.Uid,
                        $"Prefab.Nodes[{i}]",
                        map,
                        unresolved);
                }
            }

            // Node item references may legitimately be null at chain boundaries.
            foreach (var node in nodes)
            {
                CheckReference(node.BackwardItem, node.Uid, "BackwardItem", map, unresolved);
                CheckReference(node.ForwardItem, node.Uid, "ForwardItem", map, unresolved);
            }

            var archiveAuditComplete = errors.Count == 0;
            var sectorLoadComplete = failedSectors.Count == 0;
            var probeStatus = archiveAuditComplete &&
                              sectorLoadComplete &&
                              invalidSectorFiles.Count == 0
                ? "complete"
                : "partial";
            navigationGraphPath = WriteNavigationGraphReport(
                gameDirectory,
                mapFormatVersion,
                sectors.Length,
                loadedRequestedSectors,
                probeStatus,
                roadItems,
                graphBuild,
                connectivity,
                roadDirectionCatalog.Warnings);
            var integrityStatus = DetermineIntegrityStatus(unresolved);
            if (integrityStatus != "degraded"
                && (graphBuild.DiagnosticCount > 0
                    || graphBuild.ExcludedUnknownDirectionRoadCount > 0
                    || roadDirectionCatalog.Warnings.Count > 0))
            {
                integrityStatus = "partial";
            }

            var report = new ArchiveMapProbeReport(
                CreatedUtc: DateTimeOffset.UtcNow,
                ProbeStatus: probeStatus,
                IntegrityStatus: integrityStatus,
                ArchiveAuditComplete: archiveAuditComplete,
                ArchiveErrors: errors,
                GameDirectory: gameDirectory,
                Archives: archiveNames,
                MapFormatVersion: mapFormatVersion,
                SectorFiles: sectorFileCounts,
                RequestedSectors: sectors.Length,
                RequestedSectorCoordinates: sectors
                    .Select(sector => $"({sector.X}, {sector.Z})")
                    .ToList(),
                LoadedSectors: loadedRequestedSectors,
                FailedSectors: failedSectors,
                InvalidSectorFiles: invalidSectorFiles,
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
                MissingNodeUidCount: unresolved.Count(reference =>
                    reference.Classification == "missing_node_uid"),
                ItemInstanceMismatchCount: unresolved.Count(reference =>
                    reference.Classification == "item_instance_mismatch"),
                NodeInstanceMismatchCount: unresolved.Count(reference =>
                    reference.Classification == "node_instance_mismatch"),
                NullRequiredReferenceCount: unresolved.Count(reference =>
                    reference.Classification == "null_required_reference"),
                InconsistentLinkCount: unresolved.Count(reference =>
                    reference.Classification == "inconsistent_link"),
                UniqueMissingUidCount: unresolved
                    .Where(reference => reference.Classification == "missing_item_uid")
                    .Select(reference => reference.MissingUid)
                    .OfType<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count(),
                UniqueMissingNodeUidCount: unresolved
                    .Where(reference => reference.Classification == "missing_node_uid")
                    .Select(reference => reference.MissingUid)
                    .OfType<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count(),
                RoadNodeReferenceIssues: unresolved.Count(reference =>
                    reference.Field is "Road.Node" or "Road.ForwardNode"),
                PrefabNodeReferenceIssues: unresolved.Count(reference =>
                    reference.Field.StartsWith("Prefab.Nodes", StringComparison.Ordinal)),
                BackwardItemUnresolved: unresolved.Count(reference => reference.Field == "BackwardItem"),
                ForwardItemUnresolved: unresolved.Count(reference => reference.Field == "ForwardItem"),
                UnresolvedReferences: unresolved.ToList(),
                GraphNodeCount: graphBuild.Graph.Nodes.Count,
                GraphDirectedEdgeCount: graphBuild.DirectedEdgeCount,
                IncludedRoadCount: graphBuild.IncludedRoadCount,
                ExcludedGpsAvoidRoadCount: graphBuild.ExcludedGpsAvoidRoadCount,
                ExcludedUnknownDirectionRoadCount: graphBuild.ExcludedUnknownDirectionRoadCount,
                ClosedRoadCount: graphBuild.ClosedRoadCount,
                GraphDiagnosticCount: graphBuild.DiagnosticCount,
                Connectivity: connectivity,
                GraphDiagnostics: graphBuild.DiagnosticSamples.ToList(),
                DirectionWarnings: roadDirectionCatalog.Warnings.ToList(),
                NavigationGraphPath: navigationGraphPath,
                PrefabNavigationGraphPath: prefabNavigation.OutputPath,
                PrefabNavigationCurveCount: prefabNavigation.CurveCount,
                PrefabNavigationTransitionCount: prefabNavigation.TransitionCount,
                PrefabNavigationConnectorCount: prefabNavigation.PrefabConnectorCount,
                PrefabNavigationDiagnosticCount: prefabNavigation.DiagnosticCount);

            var outputPath = WriteReport(report);

            Console.WriteLine($"[ArchiveMapProbe] Формат карты: {mapFormatVersion}");
            Console.WriteLine(
                $"[ArchiveMapProbe] Загружено запрошенных секторов: {loadedRequestedSectors}/{sectors.Length}");
            Console.WriteLine(
                $"[ArchiveMapProbe] Не загружено секторов: {failedSectors.Count}; " +
                $"некорректных имён: {invalidSectorFiles.Count}");
            Console.WriteLine(
                $"[ArchiveMapProbe] Nodes={nodes.Length}, MapItems={items.Length}, Roads={roads}, Prefabs={prefabs}");
            Console.WriteLine(
                $"[ArchiveMapProbe] Unresolved={report.UnresolvedReferenceCount}, " +
                $"missing UID={report.MissingItemUidCount}, " +
                $"unique missing item UID={report.UniqueMissingUidCount}, " +
                $"missing node UID={report.MissingNodeUidCount}, " +
                $"item instance mismatch={report.ItemInstanceMismatchCount}, " +
                $"node instance mismatch={report.NodeInstanceMismatchCount}, " +
                $"null required={report.NullRequiredReferenceCount}, " +
                $"inconsistent links={report.InconsistentLinkCount}, " +
                $"Road endpoint issues={report.RoadNodeReferenceIssues}, " +
                $"Prefab node issues={report.PrefabNodeReferenceIssues}, " +
                $"BackwardItem={report.BackwardItemUnresolved}, ForwardItem={report.ForwardItemUnresolved}");
            Console.WriteLine($"[ArchiveMapProbe] Статус загрузки: {probeStatus}");
            Console.WriteLine($"[ArchiveMapProbe] Целостность ссылок и графа: {integrityStatus}");
            Console.WriteLine(
                $"[Graph] nodes={graphBuild.Graph.Nodes.Count}, directedEdges={graphBuild.DirectedEdgeCount}, " +
                $"roadsIncluded={graphBuild.IncludedRoadCount}/{graphBuild.InputRoadCount}, " +
                $"gpsAvoid={graphBuild.ExcludedGpsAvoidRoadCount}, " +
                $"unknownDirection={graphBuild.ExcludedUnknownDirectionRoadCount}, " +
                $"closed={graphBuild.ClosedRoadCount}");
            Console.WriteLine(
                $"[Graph] weakComponents={connectivity.WeakComponentCount}, " +
                $"isolatedNodes={connectivity.IsolatedNodeCount}, " +
                $"largestComponent={connectivity.LargestComponentNodeCount}");
            Console.WriteLine($"[Graph] Экспорт графа: {navigationGraphPath}");
            Console.WriteLine(
                $"[PrefabNav] prefabs={prefabNavigation.LoadedPrefabCount}/{prefabNavigation.PrefabCount}, " +
                $"curves={prefabNavigation.CurveCount}, transitions={prefabNavigation.TransitionCount}, " +
                $"physicalConnectors={prefabNavigation.PrefabConnectorCount}, " +
                $"diagnostics={prefabNavigation.DiagnosticCount}");
            Console.WriteLine($"[PrefabNav] Экспорт AI-сети префабов: {prefabNavigation.OutputPath}");
            Console.WriteLine($"[ArchiveMapProbe] JSON: {outputPath}");

            if (routeRequest is not null)
            {
                var route = ShortestPathRouter.FindShortestRoute(
                    graphBuild.Graph,
                    routeRequest.Start,
                    routeRequest.Destination,
                    routeRequest.MaximumSnapDistanceMeters);

                var routeJsonPath = WriteNavigationRouteReport(
                    gameDirectory,
                    mapFormatVersion,
                    probeStatus,
                    integrityStatus,
                    routeRequest,
                    graphBuild,
                    route,
                    roadItems);

                Console.WriteLine(
                    $"[Route] Граф: nodes={graphBuild.Graph.Nodes.Count}, " +
                    $"roads={graphBuild.IncludedRoadCount}/{graphBuild.InputRoadCount}, " +
                    $"GPS-avoid excluded={graphBuild.ExcludedGpsAvoidRoadCount}, " +
                    $"diagnostics={graphBuild.DiagnosticCount}");
                Console.WriteLine($"[Route] JSON: {routeJsonPath}");

                if (!route.Found)
                {
                    Console.Error.WriteLine($"[Route] Маршрут не найден: {route.FailureReason}");
                    return 3;
                }

                Console.WriteLine(
                    $"[Route] Кратчайший путь: {route.TotalDistanceMeters!.Value:F1} м, " +
                    $"roads={route.Segments.Count(edge => edge.Kind == NavigationEdgeKind.Road)}, " +
                    $"prefabCurves={route.Segments.Count(edge => edge.Kind == NavigationEdgeKind.PrefabCurve)}, " +
                    $"expanded={route.ExpandedNodeCount}");
                var startSnap = route.StartSnap
                    ?? throw new InvalidOperationException("A found route must include a start snap.");
                var destinationSnap = route.DestinationSnap
                    ?? throw new InvalidOperationException("A found route must include a destination snap.");

                Console.WriteLine(
                    $"[Route] Start Node=0x{startSnap.NodeUid:X16}, " +
                    $"snap={startSnap.DistanceMeters:F1} м; " +
                    $"Destination Node=0x{destinationSnap.NodeUid:X16}, " +
                    $"snap={destinationSnap.DistanceMeters:F1} м");

                return probeStatus == "complete" ? 0 : 1;
            }

            return probeStatus == "complete" ? 0 : 1;
        }
        finally
        {
            foreach (var reader in allReaders)
            {
                reader.Dispose();
            }
        }
    }

    private static string WriteNavigationGraphReport(
        string gameDirectory,
        uint mapFormatVersion,
        int requestedSectors,
        int loadedSectors,
        string probeStatus,
        IReadOnlyList<Road> roads,
        NavigationGraphBuildResult graphBuild,
        GraphConnectivityReport connectivity,
        IReadOnlyList<string> directionWarnings)
    {
        var roadGeometry = roads.Select(road =>
        {
            int sampleCount = Math.Max(1, (int)Math.Ceiling(road.Length / 50.0));
            var points = new List<object>(sampleCount + 1);

            for (int sampleIndex = 0; sampleIndex <= sampleCount; sampleIndex++)
            {
                var point = road.InterpolateCurve((float)sampleIndex / sampleCount).Position;
                points.Add(new { X = point.X, Y = point.Y, Z = point.Z });
            }

            return new
            {
                RoadUid = road.Uid,
                RoadType = road.RoadType.ToString(),
                LengthMeters = road.Length,
                GpsAvoid = road.GpsAvoid,
                ShowInUiMap = road.ShowInUiMap,
                Points = points
            };
        }).ToArray();

        var report = new
        {
            CreatedUtc = DateTimeOffset.UtcNow,
            GameDirectory = gameDirectory,
            MapFormatVersion = mapFormatVersion,
            ProbeStatus = probeStatus,
            RequestedSectors = requestedSectors,
            LoadedSectors = loadedSectors,
            GraphNodeCount = graphBuild.Graph.Nodes.Count,
            DirectedEdgeCount = graphBuild.DirectedEdgeCount,
            InputRoadCount = graphBuild.InputRoadCount,
            IncludedRoadCount = graphBuild.IncludedRoadCount,
            IncludedPrefabConnectorCount = graphBuild.IncludedPrefabConnectorCount,
            ExcludedGpsAvoidRoadCount = graphBuild.ExcludedGpsAvoidRoadCount,
            ExcludedUnknownDirectionRoadCount = graphBuild.ExcludedUnknownDirectionRoadCount,
            ClosedRoadCount = graphBuild.ClosedRoadCount,
            GraphDiagnosticCount = graphBuild.DiagnosticCount,
            GraphDiagnostics = graphBuild.DiagnosticSamples,
            DirectionWarnings = directionWarnings,
            Connectivity = connectivity,
            Nodes = graphBuild.Graph.Nodes.Values,
            Edges = graphBuild.Graph.Edges,
            Roads = roadGeometry
        };

        const string outputDirectory = "output";
        Directory.CreateDirectory(outputDirectory);
        string outputPath = Path.Combine(outputDirectory, "archive_navigation_graph.json");
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true
            }));

        return outputPath;
    }

    private static string WriteNavigationRouteReport(
        string gameDirectory,
        uint mapFormatVersion,
        string probeStatus,
        string integrityStatus,
        RouteRequest request,
        NavigationGraphBuildResult graphBuild,
        ShortestRouteResult route,
        IReadOnlyList<Road> roads)
    {
        var roadsByUid = roads.ToDictionary(road => road.Uid);
        var geometry = new List<object>();

        foreach (var segment in route.Segments)
        {
            if (segment.Kind == NavigationEdgeKind.PrefabCurve)
            {
                if (segment.GeometryStart is { } prefabStart
                    && segment.GeometryEnd is { } prefabEnd)
                {
                    if (geometry.Count == 0)
                    {
                        geometry.Add(new { X = prefabStart.X, Y = 0.0, Z = prefabStart.Z });
                    }

                    geometry.Add(new { X = prefabEnd.X, Y = 0.0, Z = prefabEnd.Z });
                }

                continue;
            }

            if (!roadsByUid.TryGetValue(segment.RoadUid, out var road))
            {
                continue;
            }

            int sampleCount = Math.Max(1, (int)Math.Ceiling(road.Length / 25.0));
            for (int sampleIndex = 0; sampleIndex <= sampleCount; sampleIndex++)
            {
                if (geometry.Count > 0 && sampleIndex == 0)
                {
                    continue;
                }

                var curveT = (float)sampleIndex / sampleCount;
                if (segment.IsReverse)
                {
                    curveT = 1f - curveT;
                }

                var point = road.InterpolateCurve(curveT).Position;
                geometry.Add(new
                {
                    X = point.X,
                    Y = point.Y,
                    Z = point.Z
                });
            }
        }

        if (route.Found && route.Segments.Count == 0 && route.PathNodes.Count == 1)
        {
            var point = route.PathNodes[0];
            geometry.Add(new { X = point.X, Y = 0.0, Z = point.Z });
        }

        var report = new
        {
            CreatedUtc = DateTimeOffset.UtcNow,
            Status = route.Found ? "route_found" : "no_route",
            Objective = "shortest_distance",
            MapFormatVersion = mapFormatVersion,
            ProbeStatus = probeStatus,
            IntegrityStatus = integrityStatus,
            GameDirectory = gameDirectory,
            LoadedRoadCount = roads.Count,
            GraphNodeCount = graphBuild.Graph.Nodes.Count,
            GraphEdgeCount = graphBuild.Graph.Edges.Count,
            IncludedRoadCount = graphBuild.IncludedRoadCount,
            IncludedPrefabConnectorCount = graphBuild.IncludedPrefabConnectorCount,
            InputRoadCount = graphBuild.InputRoadCount,
            ExcludedGpsAvoidRoadCount = graphBuild.ExcludedGpsAvoidRoadCount,
            GraphDiagnosticCount = graphBuild.DiagnosticCount,
            GraphDiagnosticSamples = graphBuild.DiagnosticSamples,
            RequestedStart = request.Start,
            RequestedDestination = request.Destination,
            MaximumSnapDistanceMeters = request.MaximumSnapDistanceMeters,
            StartSnap = route.StartSnap,
            DestinationSnap = route.DestinationSnap,
            TotalDistanceMeters = route.TotalDistanceMeters,
            ExpandedNodeCount = route.ExpandedNodeCount,
            FailureReason = route.FailureReason,
            Segments = route.Segments,
            GeometryWorldXZ = geometry
        };

        const string outputDirectory = "output";
        Directory.CreateDirectory(outputDirectory);
        string outputPath = Path.Combine(outputDirectory, "archive_navigation_route.json");
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true
            }));

        return outputPath;
    }

    private static string DetermineIntegrityStatus(
        List<MapReferenceDiagnostic> diagnostics)
    {
        if (diagnostics.Any(diagnostic =>
            diagnostic.Classification is
                "null_required_reference" or
                "inconsistent_link" or
                "item_instance_mismatch" or
                "node_instance_mismatch"))
        {
            return "degraded";
        }

        if (diagnostics.Any(diagnostic =>
            diagnostic.Classification is "missing_item_uid" or "missing_node_uid"))
        {
            return "partial";
        }

        return "clean";
    }

    private static void CheckReference(
        IMapObject? reference,
        ulong ownerUid,
        string field,
        Map map,
        List<MapReferenceDiagnostic> unresolved)
    {
        if (reference is null)
        {
            return;
        }

        if (!map.MapItems.TryGetValue(reference.Uid, out var canonicalItem))
        {
            var ownerLocation = GetOwnerNodeLocation(map, ownerUid);
            unresolved.Add(new MapReferenceDiagnostic(
                OwnerUid: FormatUid(ownerUid),
                Field: field,
                MissingUid: FormatUid(reference.Uid),
                Classification: "missing_item_uid",
                OwnerNodeX: ownerLocation.X,
                OwnerNodeZ: ownerLocation.Z,
                OwnerSectorX: ownerLocation.SectorX,
                OwnerSectorZ: ownerLocation.SectorZ));
            return;
        }

        if (!ReferenceEquals(reference, canonicalItem))
        {
            var ownerLocation = GetOwnerNodeLocation(map, ownerUid);
            unresolved.Add(new MapReferenceDiagnostic(
                OwnerUid: FormatUid(ownerUid),
                Field: field,
                MissingUid: FormatUid(reference.Uid),
                Classification: "item_instance_mismatch",
                OwnerNodeX: ownerLocation.X,
                OwnerNodeZ: ownerLocation.Z,
                OwnerSectorX: ownerLocation.SectorX,
                OwnerSectorZ: ownerLocation.SectorZ));
        }
    }

    private static OwnerNodeLocation GetOwnerNodeLocation(Map map, ulong ownerUid)
    {
        if (!map.Nodes.TryGetValue(ownerUid, out var ownerNode))
        {
            return new OwnerNodeLocation(null, null, null, null);
        }

        var sector = Map.GetSectorOfCoordinate(ownerNode.Position);
        return new OwnerNodeLocation(
            ownerNode.Position.X,
            ownerNode.Position.Z,
            sector.X,
            sector.Z);
    }

    private static ReferenceStatus CheckNodeReference(
        INode? reference,
        ulong ownerUid,
        string field,
        Map map,
        List<MapReferenceDiagnostic> unresolved)
    {
        if (reference is null)
        {
            unresolved.Add(new MapReferenceDiagnostic(
                OwnerUid: FormatUid(ownerUid),
                Field: field,
                MissingUid: null,
                Classification: "null_required_reference"));
            return ReferenceStatus.NullRequired;
        }

        if (!map.Nodes.TryGetValue(reference.Uid, out var canonicalNode))
        {
            unresolved.Add(new MapReferenceDiagnostic(
                OwnerUid: FormatUid(ownerUid),
                Field: field,
                MissingUid: FormatUid(reference.Uid),
                Classification: "missing_node_uid"));
            return ReferenceStatus.MissingUid;
        }

        if (!ReferenceEquals(reference, canonicalNode))
        {
            unresolved.Add(new MapReferenceDiagnostic(
                OwnerUid: FormatUid(ownerUid),
                Field: field,
                MissingUid: FormatUid(reference.Uid),
                Classification: "node_instance_mismatch"));
            return ReferenceStatus.InstanceMismatch;
        }

        return ReferenceStatus.Canonical;
    }

    private static void CheckBidirectionalLink(
        IMapObject? linkedItem,
        Road expectedRoad,
        ulong ownerUid,
        string field,
        List<MapReferenceDiagnostic> unresolved)
    {
        if (linkedItem is null)
        {
            unresolved.Add(new MapReferenceDiagnostic(
                OwnerUid: FormatUid(ownerUid),
                Field: field,
                MissingUid: FormatUid(expectedRoad.Uid),
                Classification: "inconsistent_link",
                ExpectedUid: FormatUid(expectedRoad.Uid)));
            return;
        }

        if (linkedItem.Uid != expectedRoad.Uid)
        {
            unresolved.Add(new MapReferenceDiagnostic(
                OwnerUid: FormatUid(ownerUid),
                Field: field,
                MissingUid: FormatUid(expectedRoad.Uid),
                Classification: "inconsistent_link",
                ExpectedUid: FormatUid(expectedRoad.Uid),
                ActualUid: FormatUid(linkedItem.Uid)));
        }

        // Same UID with a different object instance is detected once by the
        // general Node.BackwardItem / Node.ForwardItem canonical-reference pass.
    }

    private enum ReferenceStatus
    {
        Canonical,
        NullRequired,
        MissingUid,
        InstanceMismatch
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

    private static DiscoveredSectorFile DescribeArchiveMapBaseFile(ArchiveMapBaseFile file)
    {
        try
        {
            var coordinate = Sector.SectorCoordsFromSectorFilePath(file.Path);
            var expectedBaseFileName =
                Sector.SectorFileNameFromSectorCoords(coordinate) + ".base";
            var actualBaseFileName = Path.GetFileName(file.Path);

            return new DiscoveredSectorFile(
                Archive: file.Archive,
                Path: file.Path,
                CoordinateX: coordinate.X,
                CoordinateZ: coordinate.Z,
                IsCanonicalFileName: string.Equals(
                    actualBaseFileName,
                    expectedBaseFileName,
                    StringComparison.OrdinalIgnoreCase),
                ExpectedBaseFileName: expectedBaseFileName,
                ParseError: null);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return new DiscoveredSectorFile(
                Archive: file.Archive,
                Path: file.Path,
                CoordinateX: null,
                CoordinateZ: null,
                IsCanonicalFileName: null,
                ExpectedBaseFileName: null,
                ParseError: $"{ex.GetType().Name}: {ex.Message}");
        }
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

    private static string WriteReport(ArchiveMapProbeReport report)
    {
        var outputDirectory = "output";
        Directory.CreateDirectory(outputDirectory);
        var outputPath = Path.Combine(outputDirectory, "archive_map_probe.json");
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return outputPath;
    }

    private static void WriteFailureReport(
        string gameDirectory,
        IEnumerable<string> archives,
        IEnumerable<string> archiveErrors,
        string error,
        List<string>? missingDataSidecars = null,
        List<string>? missingAuxSidecars = null,
        List<string>? missingDescSidecars = null,
        List<InvalidSectorFile>? invalidSectorFiles = null,
        List<DiscoveredSectorFile>? discoveredBaseFiles = null,
        List<RequestedSectorMatch>? requestedSectorMatches = null)
    {
        var createdUtc = DateTimeOffset.UtcNow;
        var report = new ArchiveMapProbeFailureReport(
            CreatedUtc: createdUtc,
            ProbeStatus: "failed",
            GameDirectory: gameDirectory,
            Archives: archives.ToList(),
            ArchiveErrors: archiveErrors.ToList(),
            Error: error,
            MissingDataSidecars: missingDataSidecars ?? [],
            MissingAuxSidecars: missingAuxSidecars ?? [],
            MissingDescSidecars: missingDescSidecars ?? [],
            InvalidSectorFiles: invalidSectorFiles ?? [],
            DiscoveredBaseFiles: discoveredBaseFiles ?? [],
            RequestedSectorMatches: requestedSectorMatches ?? []);

        var outputDirectory = "output";
        Directory.CreateDirectory(outputDirectory);
        var outputPath = Path.Combine(
            outputDirectory,
            $"archive_map_probe.failure.{createdUtc:yyyyMMddHHmmssfff}.json");
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"[ArchiveMapProbe] Диагностический JSON: {outputPath}");
    }

    private sealed record ArchiveMapProbeReport(
        DateTimeOffset CreatedUtc,
        string ProbeStatus,
        string IntegrityStatus,
        bool ArchiveAuditComplete,
        List<string> ArchiveErrors,
        string GameDirectory,
        List<string> Archives,
        uint MapFormatVersion,
        Dictionary<string, int> SectorFiles,
        int RequestedSectors,
        List<string> RequestedSectorCoordinates,
        int LoadedSectors,
        List<string> FailedSectors,
        List<InvalidSectorFile> InvalidSectorFiles,
        int NodeCount,
        int MapItemCount,
        int RoadCount,
        int PrefabCount,
        List<string> MissingDataSidecars,
        List<string> MissingAuxSidecars,
        List<string> MissingDescSidecars,
        int UnresolvedReferenceCount,
        int MissingItemUidCount,
        int MissingNodeUidCount,
        int ItemInstanceMismatchCount,
        int NodeInstanceMismatchCount,
        int NullRequiredReferenceCount,
        int InconsistentLinkCount,
        int UniqueMissingUidCount,
        int UniqueMissingNodeUidCount,
        int RoadNodeReferenceIssues,
        int PrefabNodeReferenceIssues,
        int BackwardItemUnresolved,
        int ForwardItemUnresolved,
        List<MapReferenceDiagnostic> UnresolvedReferences,
        int GraphNodeCount,
        int GraphDirectedEdgeCount,
        int IncludedRoadCount,
        int ExcludedGpsAvoidRoadCount,
        int ExcludedUnknownDirectionRoadCount,
        int ClosedRoadCount,
        int GraphDiagnosticCount,
        GraphConnectivityReport Connectivity,
        List<GraphBuildDiagnostic> GraphDiagnostics,
        List<string> DirectionWarnings,
        string NavigationGraphPath,
        string PrefabNavigationGraphPath,
        int PrefabNavigationCurveCount,
        int PrefabNavigationTransitionCount,
        int PrefabNavigationConnectorCount,
        int PrefabNavigationDiagnosticCount);

    private sealed record ArchiveMapProbeFailureReport(
        DateTimeOffset CreatedUtc,
        string ProbeStatus,
        string GameDirectory,
        List<string> Archives,
        List<string> ArchiveErrors,
        string Error,
        List<string> MissingDataSidecars,
        List<string> MissingAuxSidecars,
        List<string> MissingDescSidecars,
        List<InvalidSectorFile> InvalidSectorFiles,
        List<DiscoveredSectorFile> DiscoveredBaseFiles,
        List<RequestedSectorMatch> RequestedSectorMatches);

    private sealed record ArchiveMapBaseFile(
        string Archive,
        string Path);

    private sealed record DiscoveredSectorFile(
        string Archive,
        string Path,
        int? CoordinateX,
        int? CoordinateZ,
        bool? IsCanonicalFileName,
        string? ExpectedBaseFileName,
        string? ParseError);

    private sealed record RequestedSectorMatch(
        int X,
        int Z,
        bool FoundAsCanonicalBaseFile,
        List<DiscoveredSectorFile> CandidateFiles);

    private sealed record InvalidSectorFile(
        string Path,
        string ExceptionType,
        string Message);

    private sealed record OwnerNodeLocation(
        float? X,
        float? Z,
        int? SectorX,
        int? SectorZ);

    private sealed record MapReferenceDiagnostic(
        string OwnerUid,
        string Field,
        string? MissingUid,
        string Classification,
        string? ExpectedUid = null,
        string? ActualUid = null,
        float? OwnerNodeX = null,
        float? OwnerNodeZ = null,
        int? OwnerSectorX = null,
        int? OwnerSectorZ = null);
}

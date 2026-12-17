namespace ETS2.Navigator.Routing;

public sealed record GraphConnectivityReport(
    int WeakComponentCount,
    int IsolatedNodeCount,
    int LargestComponentNodeCount,
    IReadOnlyList<int> LargestComponentSizes);

public static class GraphConnectivityAnalyzer
{
    public static GraphConnectivityReport Analyze(NavigationGraph graph, int largestComponentsToKeep = 10)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (largestComponentsToKeep < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(largestComponentsToKeep));
        }

        var adjacency = graph.Nodes.Keys.ToDictionary(
            uid => uid,
            _ => new HashSet<ulong>());

        foreach (var edge in graph.Edges)
        {
            adjacency[edge.FromNodeUid].Add(edge.ToNodeUid);
            adjacency[edge.ToNodeUid].Add(edge.FromNodeUid);
        }

        var visited = new HashSet<ulong>();
        var componentSizes = new List<int>();

        foreach (var nodeUid in graph.Nodes.Keys.OrderBy(uid => uid))
        {
            if (!visited.Add(nodeUid))
            {
                continue;
            }

            int size = 0;
            var queue = new Queue<ulong>();
            queue.Enqueue(nodeUid);

            while (queue.TryDequeue(out var current))
            {
                size++;

                foreach (var neighbor in adjacency[current])
                {
                    if (visited.Add(neighbor))
                    {
                        queue.Enqueue(neighbor);
                    }
                }
            }

            componentSizes.Add(size);
        }

        componentSizes.Sort((left, right) => right.CompareTo(left));

        return new GraphConnectivityReport(
            componentSizes.Count,
            componentSizes.Count(size => size == 1),
            componentSizes.Count == 0 ? 0 : componentSizes[0],
            componentSizes.Take(largestComponentsToKeep).ToArray());
    }
}

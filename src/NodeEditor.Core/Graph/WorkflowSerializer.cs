using System.Text.Json;
using System.Text.Json.Serialization;

namespace NodeEditor.Core.Graph;

/// <summary>
/// Saves and loads workflows as JSON. Loading never drops anything it does not understand: nodes of
/// an unknown type, unknown settings and dangling connections all round-trip, and the validator
/// reports them.
/// </summary>
public static class WorkflowSerializer
{
    public const int CurrentSchema = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private sealed class Dto
    {
        public int Schema { get; set; } = CurrentSchema;
        public string Name { get; set; } = "";
        public TargetDto Target { get; set; } = new();
        public List<NodeDto> Nodes { get; set; } = new();
        public List<ConnectionDto> Connections { get; set; } = new();
        public List<FrameDto>? Frames { get; set; }
    }

    private sealed class FrameDto
    {
        public Guid Id { get; set; }
        public string Title { get; set; } = "";
        public string Color { get; set; } = "blue";
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public List<Guid>? Members { get; set; }
    }

    private sealed class PointDto
    {
        public double X { get; set; }
        public double Y { get; set; }
    }

    private sealed class TargetDto
    {
        public string Mode { get; set; } = "local";
        public string? AssumedFfmpegVersion { get; set; }
        public List<string>? AssumedEncoders { get; set; }
    }

    private sealed class NodeDto
    {
        public Guid Id { get; set; }
        public string Type { get; set; } = "";
        public string? Label { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double? Width { get; set; }
        public bool? AdvancedOpen { get; set; }
        public bool? Collapsed { get; set; }
        public bool? Muted { get; set; }
        public string? Color { get; set; }
        public Dictionary<string, string>? PortNames { get; set; }
        public Dictionary<string, JsonElement> Settings { get; set; } = new();
    }

    private sealed class ConnectionDto
    {
        public Guid Id { get; set; }
        public Guid FromNode { get; set; }
        public string FromPort { get; set; } = "";
        public Guid ToNode { get; set; }
        public string ToPort { get; set; } = "";
        public int Order { get; set; }
        public List<PointDto>? Waypoints { get; set; }
    }

    public static string ToJson(Workflow wf)
    {
        var dto = new Dto
        {
            Name = wf.Name,
            Target = new TargetDto
            {
                Mode = wf.Target.Mode == WorkflowMode.Local ? "local" : "export",
                AssumedFfmpegVersion = wf.Target.AssumedFfmpegVersion,
                AssumedEncoders = wf.Target.AssumedEncoders,
            },
            Nodes = wf.Nodes.Select(n => new NodeDto
            {
                Id = n.Id,
                Type = n.TypeId,
                Label = n.Label,
                X = n.X,
                Y = n.Y,
                Width = n.Width,
                AdvancedOpen = n.AdvancedOpen ? true : null,
                Collapsed = n.Collapsed ? true : null,
                Muted = n.Muted ? true : null,
                Color = n.Color,
                PortNames = n.PortNames.Count > 0 ? new Dictionary<string, string>(n.PortNames) : null,
                Settings = n.Settings.ToDictionary(
                    kv => kv.Key,
                    kv => JsonSerializer.SerializeToElement(kv.Value, Options)),
            }).ToList(),
            Connections = wf.Connections.Select(c => new ConnectionDto
            {
                Id = c.Id, FromNode = c.FromNode, FromPort = c.FromPort,
                ToNode = c.ToNode, ToPort = c.ToPort, Order = c.Order,
                Waypoints = c.Waypoints.Count == 0 ? null : c.Waypoints.Select(w => new PointDto { X = w.X, Y = w.Y }).ToList(),
            }).ToList(),
            Frames = wf.Frames.Count == 0 ? null : wf.Frames.Select(f => new FrameDto
            {
                Id = f.Id, Title = f.Title, Color = f.Color, X = f.X, Y = f.Y, Width = f.Width, Height = f.Height,
                Members = f.Members.Count == 0 ? null : f.Members.ToList(),
            }).ToList(),
        };
        return JsonSerializer.Serialize(dto, Options);
    }

    public static Workflow FromJson(string json)
    {
        var dto = JsonSerializer.Deserialize<Dto>(json, Options)
                  ?? throw new JsonException("The workflow file is empty.");
        if (dto.Schema > CurrentSchema)
            throw new JsonException(
                $"This workflow was saved by a newer version (schema {dto.Schema}); this build understands up to schema {CurrentSchema}.");

        var wf = new Workflow
        {
            Name = dto.Name,
            Target = new TargetProfile
            {
                Mode = string.Equals(dto.Target.Mode, "export", StringComparison.OrdinalIgnoreCase)
                    ? WorkflowMode.Export : WorkflowMode.Local,
                AssumedFfmpegVersion = dto.Target.AssumedFfmpegVersion,
                AssumedEncoders = dto.Target.AssumedEncoders,
            },
        };

        foreach (var n in dto.Nodes)
        {
            wf.AddNode(new NodeInstance
            {
                Id = n.Id == Guid.Empty ? Guid.NewGuid() : n.Id,
                TypeId = n.Type,
                Label = n.Label,
                X = n.X,
                Y = n.Y,
                Width = n.Width is { } w ? NodeSizing.ToStored(w) : null,
                AdvancedOpen = n.AdvancedOpen == true,
                Collapsed = n.Collapsed == true,
                Muted = n.Muted == true,
                Color = NodeColors.Normalize(n.Color),
                PortNames = n.PortNames is null ? new() : new Dictionary<string, string>(n.PortNames),
                Settings = n.Settings.ToDictionary(kv => kv.Key, kv => SettingValue.Normalize(kv.Value)),
            });
        }

        foreach (var c in dto.Connections.OrderBy(c => c.Order))
        {
            wf.AddExistingConnection(new Connection
            {
                Id = c.Id == Guid.Empty ? Guid.NewGuid() : c.Id,
                FromNode = c.FromNode, FromPort = c.FromPort,
                ToNode = c.ToNode, ToPort = c.ToPort, Order = c.Order,
                Waypoints = (c.Waypoints ?? new()).Select(w => new Waypoint(w.X, w.Y)).ToList(),
            });
        }

        foreach (var f in dto.Frames ?? new())
        {
            var frame = new FrameBox
            {
                Id = f.Id == Guid.Empty ? Guid.NewGuid() : f.Id, Title = f.Title, Color = FrameColors.Normalize(f.Color),
                X = f.X, Y = f.Y, Width = Math.Max(40, f.Width), Height = Math.Max(40, f.Height),
            };
            // A file from before frames had members: the nodes that were inside the rectangle become its members.
            if (f.Members is null)
                frame.Members.AddRange(wf.Nodes.Where(n => frame.ContainsPoint(n.X, n.Y)).Select(n => n.Id));
            else
                frame.Members.AddRange(f.Members.Where(id => wf.Nodes.Any(n => n.Id == id)));
            wf.AddFrame(frame);
        }
        return wf;
    }
}

using System.Text.Json.Serialization;

namespace XLightsMcp.Show;

// Same fields, order and JSON names as upstream's xlights/models.py.

/// <summary>An xLights output controller (e.g. Falcon F16v5, FPP), from xlights_networks.xml.</summary>
public sealed record Controller(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("controller_type")] string ControllerType,
    [property: JsonPropertyName("vendor")] string Vendor,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("ip")] string Ip,
    [property: JsonPropertyName("protocol")] string Protocol,
    [property: JsonPropertyName("max_channels")] long MaxChannels,
    [property: JsonPropertyName("active_state")] string ActiveState);

/// <summary>A sub-model within a parent model (e.g. arch top/bottom).</summary>
public sealed record SubModel(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("parent")] string Parent);

/// <summary>A light model (physical light element), from xlights_rgbeffects.xml.</summary>
public sealed record LightModel(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("display_as")] string DisplayAs,
    [property: JsonPropertyName("controller")] string Controller,
    [property: JsonPropertyName("pixel_count")] long PixelCount,
    [property: JsonPropertyName("string_type")] string StringType,
    [property: JsonPropertyName("submodels")] IReadOnlyList<SubModel> Submodels,
    [property: JsonPropertyName("face_definitions")] IReadOnlyList<string> FaceDefinitions)
{
    /// <summary>The model's category for effect selection: arch, tree, single_line, poly_line, window, custom or other.</summary>
    [JsonIgnore]
    public string ModelCategory
    {
        get
        {
            var display = DisplayAs.ToLowerInvariant();
            return display.Contains("arch") ? "arch"
                : display.Contains("tree") ? "tree"
                : display.Contains("single line") ? "single_line"
                : display.Contains("poly line") ? "poly_line"
                : display.Contains("window") ? "window"
                : display.Contains("custom") ? "custom"
                : "other";
        }
    }
}

/// <summary>A group of models that can be controlled together.</summary>
public sealed record ModelGroup(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("members")] IReadOnlyList<string> Members,
    [property: JsonPropertyName("grid_size")] string GridSize,
    [property: JsonPropertyName("layout")] string Layout);

/// <summary>A show folder's parsed configuration (upstream <c>ShowConfig</c>).</summary>
public sealed record ShowConfig(
    string ShowPath, string ShowName, IReadOnlyList<Controller> Controllers, IReadOnlyList<LightModel> Models,
    IReadOnlyList<ModelGroup> ModelGroups, long TotalChannels);

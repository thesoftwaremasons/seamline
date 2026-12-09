using System.Text.Json;

namespace Seamline.Graph.Model;

public static class WireName
{
    public static string Of<T>(T value) where T : struct, Enum =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
}

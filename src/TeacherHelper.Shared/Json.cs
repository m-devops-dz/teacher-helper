using System.Web.Script.Serialization;

namespace TeacherHelper.Shared;

/// <summary>JSON through the serializer built into .NET Framework (no extra DLL to ship).</summary>
public static class Json
{
    static JavaScriptSerializer Create() => new() { MaxJsonLength = int.MaxValue };

    public static string Serialize(object value) => Create().Serialize(value);

    public static T Deserialize<T>(string json) => Create().Deserialize<T>(json);
}

public static class JsonFile
{
    public static T Load<T>(string path) where T : new()
    {
        try
        {
            if (File.Exists(path))
            {
                var value = Json.Deserialize<T>(File.ReadAllText(path));
                if (value is not null) return value;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Could not read {path}", ex);
        }
        return new T();
    }

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, Json.Serialize(value!));
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }
}

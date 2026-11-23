using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LocalReview.Applications;

namespace LocalReview.Infrastructure.IO;

/// <summary>作業ツリーごとのステートファイルを置くフォルダー。<c>%LOCALAPPDATA%\LocalReview\instances\&lt;key&gt;</c>。</summary>
/// <param name="workTree">対象の作業ツリー。</param>
public sealed class InstanceDirectory(WorkTree workTree) {
    /// <summary>フォルダーの絶対パス。</summary>
    public string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LocalReview",
        "instances",
        workTree.Key);

    /// <summary>フォルダー内のファイルのパスを返す。フォルダーがなければ作る。</summary>
    /// <param name="fileName">ファイル名。</param>
    /// <returns>ファイルの絶対パス。</returns>
    public string GetFilePath(string fileName) {
        Directory.CreateDirectory(Path);
        return System.IO.Path.Combine(Path, fileName);
    }
}

/// <summary>JSON ファイルの読み書き。書き込みは一時ファイルを経由し、途中でクラッシュしてもファイルが壊れないようにする。</summary>
public static class JsonFile {
    /// <summary>JSON ファイルを読む。</summary>
    /// <typeparam name="T">読み込む型。</typeparam>
    /// <param name="path">ファイルのパス。</param>
    /// <param name="typeInfo">型の JSON 情報。</param>
    /// <returns>読み込んだ値。ファイルがない、または読めない形式なら <see langword="null"/>。</returns>
    public static T? Read<T>(string path, JsonTypeInfo<T> typeInfo) where T : class {
        try {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize(stream, typeInfo);
        } catch (FileNotFoundException) {
            return null;
        } catch (DirectoryNotFoundException) {
            return null;
        } catch (JsonException) {
            return null;
        }
    }

    /// <summary>JSON ファイルを書く。</summary>
    /// <typeparam name="T">書き込む型。</typeparam>
    /// <param name="path">ファイルのパス。</param>
    /// <param name="value">書き込む値。</param>
    /// <param name="typeInfo">型の JSON 情報。</param>
    public static void Write<T>(string path, T value, JsonTypeInfo<T> typeInfo) {
        var temporaryPath = $"{path}.{Environment.ProcessId}.tmp";
        using (var stream = File.Create(temporaryPath)) {
            JsonSerializer.Serialize(stream, value, typeInfo);
        }
        File.Move(temporaryPath, path, overwrite: true);
    }
}

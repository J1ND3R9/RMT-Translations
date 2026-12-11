// Сборка сайта: копирует site/ в папку вывода, собирает status.json и zip-архивы переводов.
//
// Запуск (нужен .NET 10 SDK — это file-based app, один .cs без .csproj):
//     dotnet run tools/build-site.cs -- [корень репозитория] [папка вывода]
// По умолчанию: корень — текущая папка, вывод — _site.
//
// Ошибки (неверный статус, битый JSON, перевод без "mod") валят сборку с кодом 1 — сайт тогда
// не публикуется, и сломанный перевод не уходит игрокам. Сообщения пишутся в формате аннотаций
// GitHub (::error file=…::), поэтому в Actions они видны прямо на странице запуска.

using System.Diagnostics;
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using System.Security.Cryptography;

string root = Path.GetFullPath(args.Length > 0 ? args[0] : ".");
string output = Path.GetFullPath(args.Length > 1 ? args[1] : "_site");
string siteDir = Path.Combine(root, "site");
string translationsDir = Path.Combine(root, "Translations");
const string MetaName = "meta.json";

string[] statuses = ["ready", "partial", "outdated", "planned"];

// Переводы пишутся с комментариями // и иногда с запятой в конце — RMT (Newtonsoft) это прощает,
// значит и сборка должна. Повторяющиеся ключи JsonDocument тоже допускает.
var readOptions = new JsonDocumentOptions
{
    CommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
};

int errors = 0, warnings = 0;

// --- Подготовка папки вывода ---

// Папка вывода очищается целиком, поэтому не даём случайно указать корень, site/ или Translations/.
if (!output.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
    PathEquals(output, siteDir) || PathEquals(output, translationsDir))
{
    Console.WriteLine($"Папка вывода {output} должна быть отдельной папкой внутри {root} (например _site).");
    return 2;
}
if (!Directory.Exists(siteDir)) { Console.WriteLine($"Нет папки {siteDir}"); return 2; }

if (Directory.Exists(output)) Directory.Delete(output, true);
CopyDirectory(siteDir, output);
string downloadsDir = Path.Combine(output, "downloads");
Directory.CreateDirectory(downloadsDir);

// --- Авторы ---

// authors.json необязателен: кого в нём нет, сайт покажет инициалами.
var authorInfo = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
string authorsPath = Path.Combine(root, "authors.json");
JsonDocument? authorsDoc = File.Exists(authorsPath) ? ReadJson(authorsPath) : null;
if (authorsDoc != null)
{
    if (authorsDoc.RootElement.ValueKind != JsonValueKind.Object)
        Error(authorsPath, "authors.json должен быть объектом { \"Имя\": { … } }");
    else
        foreach (JsonProperty p in authorsDoc.RootElement.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.Object) authorInfo[p.Name] = p.Value;
            else Warn(authorsPath, $"автор \"{p.Name}\": значение должно быть объектом");
        }
}

// --- Моды ---

var mods = new JsonArray();
var usedAuthors = new JsonObject();

string[] modDirs = Directory.Exists(translationsDir)
    ? Directory.GetDirectories(translationsDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray()
    : [];

foreach (string dir in modDirs)
{
    string id = Path.GetFileName(dir);
    string metaPath = Path.Combine(dir, MetaName);
    if (!File.Exists(metaPath)) { Warn(dir, $"нет {MetaName} — мод не попадёт на сайт"); continue; }

    using JsonDocument? metaDoc = ReadJson(metaPath);
    if (metaDoc == null) continue;
    JsonElement meta = metaDoc.RootElement;
    if (meta.ValueKind != JsonValueKind.Object) { Error(metaPath, "meta.json должен быть объектом"); continue; }

    string? status = Str(meta, "status");
    if (status == null || !statuses.Contains(status))
    {
        Error(metaPath, $"status \"{status}\" — допустимы: {string.Join(", ", statuses)}");
        continue;
    }

    // Всё, кроме meta.json, — файлы мода: они же уйдут в архив. meta.json исключается на любой глубине:
    // попав к игроку, он был бы прочитан RMT как перевод без "mod" и дал бы ошибку в логе.
    List<string> files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
        .Where(f => !Path.GetFileName(f).Equals(MetaName, StringComparison.OrdinalIgnoreCase))
        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
        .ToList();

    // Название из meta.json важнее названия из перевода: так его можно поправить для сайта,
    // не трогая перевод. Для «На примете» перевода нет, и название есть только в meta.json.
    string? name = Str(meta, "name");
    string? guid = null;
    var authors = new List<string>();
    bool hasTranslation = false;

    foreach (string file in files.Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
    {
        using JsonDocument? doc = ReadJson(file);
        if (doc == null) continue;
        JsonElement t = doc.RootElement;
        if (t.ValueKind != JsonValueKind.Object) { Error(file, "файл перевода должен быть объектом"); continue; }

        string? mod = Str(t, "mod"), assembly = Str(t, "assembly");
        if (mod == null && assembly == null)
        {
            Error(file, "нет поля \"mod\" или \"assembly\" — RMT не примет этот файл");
            continue;
        }

        hasTranslation = true;
        guid ??= mod ?? assembly;     // нужен сайту только для поиска
        name ??= Str(t, "name");
        foreach (string a in ReadAuthors(t))
            if (!authors.Contains(a, StringComparer.OrdinalIgnoreCase)) authors.Add(a);
    }

    bool planned = status == "planned";
    if (!planned && !hasTranslation)
    {
        Error(metaPath, $"статус \"{status}\", но в папке нет файла перевода (для мода без перевода — \"planned\")");
        continue;
    }

    var entry = new JsonObject { ["id"] = id, ["name"] = name ?? id, ["status"] = status };
    Put(entry, "guid", guid);
    Put(entry, "modVersion", Str(meta, "modVersion"));
    Put(entry, "requiresRmt", Str(meta, "requiresRmt"));
    Put(entry, "nexus", Str(meta, "nexus"));
    Put(entry, "comment", Str(meta, "comment"));

    if (!planned)
    {
        Put(entry, "updated", LastChanged(files));
        string zipName = id + ".zip";
        WriteZip(Path.Combine(downloadsDir, zipName), id, dir, files);
        entry["download"] = "downloads/" + zipName;     // относительный путь: сайт живёт по адресу /<репо>/
        entry["hash"] = ContentHash(dir, files);
    }

    var authorKeys = new JsonArray();
    foreach (string a in authors)
    {
        authorKeys.Add(JsonValue.Create(a));
        if (!usedAuthors.ContainsKey(a) && authorInfo.TryGetValue(a, out JsonElement info))
            usedAuthors[a] = JsonNode.Parse(info.GetRawText());
    }
    entry["authors"] = authorKeys;

    mods.Add(entry);
    Console.WriteLine($"  {id}: {status}, файлов {files.Count}{(authors.Count > 0 ? ", авторы: " + string.Join(", ", authors) : "")}");
}

if (errors > 0)
{
    Console.WriteLine($"Сборка не удалась: ошибок {errors}, предупреждений {warnings}.");
    return 1;
}

var result = new JsonObject
{
    ["generated"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
    ["mods"] = mods,
    ["authors"] = usedAuthors,
};
// UnsafeRelaxedJsonEscaping — кириллица пишется как есть, а не А…: файл читается глазами при отладке.
// «Unsafe» относится к вставке JSON прямо в HTML; сайт же получает его через fetch и выводит через textContent.
var writeOptions = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
File.WriteAllText(Path.Combine(output, "status.json"), result.ToJsonString(writeOptions));

Console.WriteLine($"Готово: модов {mods.Count}, предупреждений {warnings} → {output}");
return 0;

// ---------- Вспомогательное ----------

JsonDocument? ReadJson(string path)
{
    try
    {
        // ReadAllText сам снимает BOM — Utf8JsonReader на нём бы споткнулся.
        return JsonDocument.Parse(File.ReadAllText(path), readOptions);
    }
    catch (JsonException ex)
    {
        Error(path, "ошибка JSON: " + ex.Message);
        return null;
    }
}

static string? Str(JsonElement obj, string name)
{
    return obj.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String &&
           !string.IsNullOrWhiteSpace(v.GetString())
        ? v.GetString()!.Trim()
        : null;
}

static void Put(JsonObject obj, string name, string? value)
{
    if (value != null) obj[name] = value;
}

// Как в RMT: "authors" — строка "A, B" или массив строк.
static IEnumerable<string> ReadAuthors(JsonElement t)
{
    if (!t.TryGetProperty("authors", out JsonElement a)) return [];
    if (a.ValueKind == JsonValueKind.String)
        return a.GetString()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (a.ValueKind == JsonValueKind.Array)
        return a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()!.Trim()).Where(x => x.Length > 0).ToArray();
    return [];
}

// Дата последнего коммита, затронувшего файлы перевода (meta.json не считается: правка статуса
// или ссылки на Nexus — не обновление перевода). Для незакоммиченных файлов при локальной сборке
// git ничего не вернёт — тогда берём дату изменения файла.
string? LastChanged(List<string> files)
{
    if (files.Count == 0) return null;
    try
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string arg in new[] { "log", "-1", "--format=%cs", "--" }) psi.ArgumentList.Add(arg);
        foreach (string f in files) psi.ArgumentList.Add(Path.GetRelativePath(root, f));
        using Process p = Process.Start(psi)!;
        string date = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        if (p.ExitCode == 0 && date.Length == 10) return date;
    }
    catch (System.ComponentModel.Win32Exception) { /* git не найден — ниже дата файла */ }
    return files.Max(f => File.GetLastWriteTimeUtc(f)).ToString("yyyy-MM-dd");
}

string ContentHash(string dir, IEnumerable<string> files)
{
    using var sha = SHA256.Create();
    string Hex(byte[] data) => BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();

    var lines = files
        .Select(f => new { Full = f, Rel = f.Substring(dir.Length + 1).Replace('\\', '/') })
        .OrderBy(f => f.Rel, StringComparer.Ordinal)
        .Select(f => f.Rel + "\t" + Hex(File.ReadAllBytes(f.Full)));

    return Hex(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
}

// В архиве лежит папка мода целиком (CasualtyPsychology/…): игрок распаковывает его в
// BepInEx\plugins\RMT\Translations, и инструкция одна для мода из одного файла и из двадцати.
void WriteZip(string zipPath, string id, string dir, List<string> files)
{
    using ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
    foreach (string file in files)
    {
        // Внутри zip разделитель всегда «/», иначе на Windows-сборке архив распакуется криво.
        string entryName = id + "/" + Path.GetRelativePath(dir, file).Replace('\\', '/');
        zip.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
    }
}

static void CopyDirectory(string from, string to)
{
    Directory.CreateDirectory(to);
    foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
    {
        string target = Path.Combine(to, Path.GetRelativePath(from, file));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(file, target, true);
    }
}

static bool PathEquals(string a, string b) =>
    string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

void Error(string path, string message)
{
    errors++;
    Console.WriteLine($"::error file={Rel(path)}::{Rel(path)}: {message}");
}

void Warn(string path, string message)
{
    warnings++;
    Console.WriteLine($"::warning file={Rel(path)}::{Rel(path)}: {message}");
}

string Rel(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

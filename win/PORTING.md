# Porting PhotoMerge from Swift to C#

The Windows app is a faithful port of the macOS app in `../app/Sources/*.swift`.
The engine goes to `src/PhotoMerge.Core/` (one `.cs` per `.swift`, same file name),
the tests to `tests/PhotoMerge.Tests/`. **Translate, do not redesign**: same types,
same members, same algorithms, same SQL, same strings, same comments (keep the doc
comments — they carry the reasons). Behaviour must match line for line, because the
Swift tests are ported 1:1 and must pass.

Several people port different files at the same time, so every name must be
predictable from the Swift name alone. Follow these rules exactly.

## Already written — read these first, use them, do not rewrite them

- `Catalog.cs` — `Catalog`, `Statement`, `Snapshot`.
- `Support.cs` — `Clock`, `Paths`, `Glob`, `Fmt`.
- `Format.cs` — the free functions of `Format.swift` (`ByteString`, `Pretty`,
  `PrettyPlace`, `IsInferred`, `DebugLog`, `PlaceLabel`) and `Crash.Point`.
  They are imported globally (`global using static PhotoMerge.Format`).
- `Extract.cs` — `Facts`, `Extractor`, `Grids`.  `VideoExtract.cs` — `VideoFacts`, `VideoExtractor`, `Mp4`.
- `Platform.cs` — `Platform.AppDataDir()`, `LocateTool`, `Trash`, `Untrash`, `TrashFolder`, `Reveal`, `Open`.

## Naming

- Everything is in `namespace PhotoMerge;` (file-scoped), `public`.
- Type names are unchanged. Nested types stay nested (`Clusterer.Item`, `Resolver.Claim`, `Ingest.Stop`).
- Methods, properties, fields, tuple elements, enum cases: **PascalCase of the Swift name**,
  nothing else changed: `longestChain` → `LongestChain`, `utcOffset` → `UtcOffset`,
  `fileID` → `FileID`, `clusterID` → `ClusterID`, `maeHi` → `MaeHi`, `sha256` → `Sha256`,
  `haversineKM` → `HaversineKM`, `dayRadiusKM` → `DayRadiusKM`, `isEmpty` → `IsEmpty`.
  Parameters and locals stay camelCase.
- Swift argument labels become parameter names: `cluster(items, radius: r, decisions: d)` →
  `Cluster(items, radius: r, decisions: d)`; default values are kept. An unlabelled
  Swift parameter (`_ c: Catalog`) is an ordinary positional parameter named as in Swift.
- If a member name would equal its enclosing type's name (illegal in C#), or a Swift name
  is a C# keyword, append `Value` (`Claim.Claim` → `ClaimValue`) or prefix `@` for keywords
  used as parameter names (`@in`, `@out`, `@lock`, `@params`).

## Types

| Swift | C# |
|---|---|
| `enum X { static func … }` (namespace) | `public static class X` |
| `enum Kind: String { case image, video }` | `public enum Kind { Image, Video }` plus, in the same static class or as extension methods in the same file, `RawValue(this Kind)` returning the **exact Swift raw string** and `KindFrom(string?)` → `Kind?`. Raw strings go into SQL and are asserted in tests. |
| `enum` with associated values (`Names.Claim`) | `abstract record` base with nested `sealed record` cases: `Names.Claim.Wall(string T, string Rule)`, `Names.Claim.Utc(double T, string Rule)`. Positional members are named by the Swift label, or `T`, `A`, `B`… in order when unlabelled — say so in a comment. |
| `struct` | `public sealed record X` with `{ get; set; }` properties and the Swift defaults; give it a constructor only where Swift has a custom `init`. Use object initialisers at call sites (`new Item { Id = 1, … }`). `let` fields may be `{ get; init; }`. **Swift structs copy on assignment**: wherever the Swift code copies a struct and then mutates the copy (`var b = a; b.x = 1`, or mutating an element taken out of an array), write `a with { }` so the original is not changed. Records give `Equatable` for free; a record holding a collection that is compared in Swift needs a hand-written `Equals`/`GetHashCode`. Small `Hashable` key structs (`PairKey`) → `readonly record struct`. |
| `final class` | `public sealed class` |
| `Int` | `int` — except **byte counts and sums of bytes, which are `long`** (`size`, `bytes`, `wasted`, anything totalled from them; a library can exceed 2 GB). Use `Statement.Long(i)` / `Bind(i, long?)` for them. |
| `UInt64` | `ulong` (`Statement.UInt64(i)`), `UInt8` → `byte`, `[UInt8]` and `Data` → `byte[]` |
| `Double` | `double` |
| `String?`, `Int?`, … | `string?`, `int?`, … with nullable reference types enabled |
| `[T]` | `List<T>` (parameters may take `IReadOnlyList<T>`), `[K: V]` → `Dictionary<K, V>`, `Set<T>` → `HashSet<T>` |
| tuples `(a: Int, b: String)` | value tuples `(int A, string B)` |
| `URL` (a file) | `string` — an absolute native path. `URL(fileURLWithPath: p)` is just `p`. |
| `Date` | `double` epoch seconds wherever Swift goes straight to `timeIntervalSince1970`; `DateTime` (UTC) otherwise. `Date()` now → `Clock.Now()`. |
| `throws` | throws an exception; `try?` → catch and yield `null`/ignore; `try!` → just call |
| `guard let x = y else { return }` | `if (y is not {} x) return;` or the plain null check |
| closures | `Action<…>` / `Func<…>`; a defaulted closure parameter → nullable with `null` default, invoked with `?.Invoke` |

## Catalog and SQL

```csharp
using var st = c.Prepare("SELECT id, path FROM file WHERE source_id = ?;");   // throws CatalogException
st.Bind(1, sid);
while (st.Step()) rows.Add((st.Int(0), st.Text(1) ?? ""));
```

- `try? c.prepare(…)` → `c.TryPrepare(…)` (null on failure). `st.finalize()` → `st.Close()`,
  or better `using var st`. `try? c.transaction { … }` → `c.TryTransaction(() => { … })`;
  `try c.transaction { … }` → `c.Transaction(() => { … })`.
- Readers: `Int`, `Long`, `UInt64`, `Double`, `Text`, `Blob`, `IsNull`, and `IntOrNull`,
  `LongOrNull`, `DoubleOrNull`, `UInt64OrNull` for `st.isNull(i) ? nil : st.x(i)`.
- `Bind` has overloads for `string?`, `int?`, `long?`, `double?`, `ulong?`, `byte[]?`, `bool`.
  A bare `null` is ambiguous: use `BindNull(i)` or cast.
- `c.url` → `c.Url` (a path string). SQL text is copied verbatim.

## Strings, numbers, dates

- The process culture is forced to invariant (see `Support.cs`). Still: parse with
  `Fmt.ParseDouble/ParseInt/ParseLong`; format with interpolation inside `Fmt.F($"…")`
  when a number has a format (`String(format: "%.1f", x)` → `Fmt.F($"{x:0.0}")`,
  `%02d` → `{x:00}`, `%04d` → `{x:0000}`, `%+03d` needs care — write the sign yourself).
- Swift's `"\(someDouble)"` prints `3.0`, C# prints `3` — use `Fmt.Swift(x)` where a
  double is interpolated bare into a string that is stored, shown or compared.
- String comparison is always ordinal: `StartsWith(x, StringComparison.Ordinal)`,
  `string.CompareOrdinal`, `lowercased()` → `ToLowerInvariant()`, `sorted()` of strings →
  `OrderBy(x => x, StringComparer.Ordinal)`.
- `sorted { … }` / `sort { … }` → LINQ `OrderBy…ThenBy` (stable) or `List.Sort` with a
  comparison that is a total order. Swift's comparator returns "a before b"; convert carefully.
- `NSRegularExpression` → `Regex` with `RegexOptions.CultureInvariant` (+ `IgnoreCase` where Swift had `.caseInsensitive`). Patterns are copied verbatim.
- `JSONSerialization` → `System.Text.Json` (`JsonDocument`). `JSONEncoder` output that tests
  compare or that is stored must keep the same keys.
- Calendar arithmetic in UTC → `DateTime` with `DateTimeKind.Utc`, or plain arithmetic.
  `TimeZone(identifier:)` → `TimeZoneInfo.FindSystemTimeZoneById(id)` in a try/catch (IANA ids
  work on Windows too); `TimeZone.current` → `TimeZoneInfo.Local`.
- Integer division and `%` behave the same as Swift for the signs used; `&+`, `&*`
  (wrapping) → `unchecked`. `nonzeroBitCount` → `System.Numerics.BitOperations.PopCount`.
- `log2` → `Math.Log2`; `.rounded()` rounds half away from zero → `Math.Round(x, MidpointRounding.AwayFromZero)`.

## Paths (this is where Windows differs)

- `file.path` in the catalog is the native absolute path (`C:\Users\…\a.jpg`).
  `file.rel_path` is **always stored with `/`** between components (`Paths.Slashed`,
  `Paths.Relative(path, root)`), so album and exclusion rules are platform-independent.
- Never write `"/"` or `"\\"` to build or split a native path. Use `Paths`:
  `(p as NSString).lastPathComponent` → `Paths.FileName(p)`; `deletingLastPathComponent` → `Paths.Dir(p)`;
  `pathExtension` → `Paths.Ext(p)` (no dot); `deletingPathExtension` → `Paths.DropExt(p)`;
  `appendingPathComponent` → `Paths.Join(dir, name)`; `pathComponents` of a relative path → `Paths.Components(rel)`;
  `p.hasPrefix(root + "/")` → `Paths.IsInside(p, root)`.
- Output paths the Swift code builds as `"2019/07/x.jpg"` relative strings stay slashed
  while they are relative, and become native with `Paths.Join(root, parts…)` when they
  touch the disk.
- Where Swift code special-cases `.photoslibrary` packages, keep it: a Mac drive can be
  plugged into a PC.
- `FileManager.default.fileExists` → `File.Exists` / `Directory.Exists` (a file check
  must not accept a directory and vice versa — look at what the Swift meant).
  `contents(atPath:)` → `File.ReadAllBytes` in try/catch. `fnmatch(p, s, 0) == 0` → `Glob.Match(p, s)`.
  `realpath` → `Paths.Real`.
- The file system on Windows ignores case. Do not add case-folding the Swift did not
  have, except where a comparison of two *paths* decides something.

## Concurrency

- `DispatchQueue.concurrentPerform(iterations: n) { slot in … }` → `Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = n }, slot => { … })`.
- `NSLock` → a private `object` and `lock`.
- `Ingest.workers` → `Math.Max(2, Environment.ProcessorCount - 2)`.

## What not to do

- Do not edit files you were not assigned, and do not add NuGet packages.
- Do not "improve" the algorithms, reorder checks, or rename things beyond the rules above.
- Do not leave anything unported or stubbed with `throw new NotImplementedException()`.
  If something truly cannot be ported (an Apple-only API), port its *behaviour* with
  what .NET offers and say what you did in your report.
- `dotnet build src/PhotoMerge.Core` may be run to check your own files. Other files are
  being written at the same time, so errors about types that do not exist *yet* are
  expected: fix every error that is in your files and about your code, ignore the rest.

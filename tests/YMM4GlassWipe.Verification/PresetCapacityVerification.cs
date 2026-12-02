// SPDX-License-Identifier: MPL-2.0

using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Data;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.UndoRedo;
using YmmJson = YukkuriMovieMaker.Json.Json;

namespace YMM4GlassWipe.Verification;

internal static class PresetCapacityVerification
{
    public static void VerifyMaximumRoundTrip()
    {
        foreach (var count in new[] { 32, 64 })
        {
            var document = CreateDocument(count, 512);
            Check(WipeStrokeDocumentCodec.TryEncode(document, out var path, out var error), error ?? "最大軌跡を保存できません。");
            Check(WipeStrokeDocumentCodec.TryDecode(path, out var restored), "自ら保存した最大軌跡を読めません。");
            CheckDocumentValues(document, restored);
            Check(restored.Strokes.Count == count && restored.Strokes.All(stroke => stroke.Points.Count == 512),
                "点を黙って切り捨ててはいけません。");
            Check(WipeStrokeDocumentCodec.Encode(restored) == path, "点の値と順序を往復で維持する必要があります。");
            var state = new DetailedWipePresetState { CustomPathData = path };
            Check(DetailedWipePresetCodec.TryEncode(state, out var encoded, out error), error ?? "最大軌跡のStateを保存できません。");
            Check(DetailedWipePresetCodec.TryDecode(encoded, out var decoded) && decoded.CustomPathData == path,
                "入れ子JSONのエスケープを含めて往復する必要があります。");
            Check(WipeStrokeDocumentCodec.TryDecode(decoded.CustomPathData, out var stateDocument), "State内の軌跡を読めません。");
            CheckDocumentValues(document, stateDocument);
            foreach (var request in new[]
            {
                DetailedWipePresetExchangeCodec.EncodeSnapshot(WipePathInputMode.StrokeCollection, state),
                DetailedWipePresetExchangeCodec.EncodeApply(DetailedWipePresetScope.All, state),
            })
            {
                Check(DetailedWipePresetExchangeCodec.TryDecode(request, out var exchange) && exchange.State.CustomPathData == path,
                    "最大軌跡をUIの取得・適用形式でも維持する必要があります。");
                Check(WipeStrokeDocumentCodec.TryDecode(exchange.State.CustomPathData, out var exchangeDocument), "交換データ内の軌跡を読めません。");
                CheckDocumentValues(document, exchangeDocument);
            }
        }
    }

    public static void VerifyEncodeRejection()
    {
        Check(!WipeStrokeDocumentCodec.TryEncode(null, out _, out _) &&
            !DetailedWipePresetCodec.TryEncode(null, out _, out _) &&
            !DetailedWipePresetExchangeCodec.TryEncodeSnapshot(WipePathInputMode.StrokeCollection, null, null, null, out _) &&
            !DetailedWipePresetExchangeCodec.TryEncodeApply(DetailedWipePresetScope.All, null, null, out _),
            "TryEncode経路の不正入力を未処理例外にしてはいけません。");
        foreach (var document in new[] { CreateDocument(65, 1), CreateDocument(1, 513) })
        {
            var before = JsonSerializer.Serialize(document);
            Check(!WipeStrokeDocumentCodec.TryEncode(document, out var encoded, out var error) &&
                encoded.Length == 0 && error is not null, "要素数超過は切捨てではなく失敗にする必要があります。");
            Check(before == JsonSerializer.Serialize(document), "拒否時に元のDocumentを変更してはいけません。");
        }
        var tooMany = "v2:{\"dataSchemaVersion\":2,\"strokes\":[{\"points\":[" +
            string.Join(',', Enumerable.Repeat("{}", 513)) + "]}]}";
        Check(!WipeStrokeDocumentCodec.TryDecode(tooMany, out _), "大量の小さな点も読込前に拒否する必要があります。");
        Check(!WipeStrokeDocumentCodec.TryDecode("v2:" + new string(' ', WipeDataLimits.StrokeCharacters), out _),
            "文字数上限を超える入力を拒否する必要があります。");
    }

    public static void VerifyStoreCapacityAndPreservation()
    {
        var root = NewRoot();
        var path = Path.Combine(root, "presets.json");
        var initial = new DetailedWipeUserPresetStore(path);
        var state = new DetailedWipePresetState();
        Check(initial.Upsert("一件目", DetailedWipePresetScope.All, state, out _, out var error), error ?? "初回保存に失敗しました。");
        var original = File.ReadAllBytes(path);
        var sentinel = Path.Combine(root, "presets.json.tmp");
        File.WriteAllText(sentinel, "利用者の既存の一時ファイル");
        var constrained = new DetailedWipeUserPresetStore(path, maximumFileBytes: original.Length + original.Length / 2);
        Check(!constrained.Upsert("二件目", DetailedWipePresetScope.All, state, out _, out error) && error is not null,
            "個々が正常でも合計容量を超える保存を拒否する必要があります。");
        Check(SHA256.HashData(original).SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))),
            "容量拒否時に元ファイルのハッシュを変更してはいけません。");
        Check(!File.Exists(path + ".bak") && File.ReadAllText(sentinel) == "利用者の既存の一時ファイル",
            "容量拒否時にバックアップや対象外ファイルを変更してはいけません。");
        var exact = new DetailedWipeUserPresetStore(path, maximumFileBytes: original.Length);
        Check(exact.Load(out error).Count == 1 && error is null, "上限と同じUTF-8容量を読み込む必要があります。");
        var smaller = new DetailedWipeUserPresetStore(path, maximumFileBytes: original.Length - 1);
        Check(smaller.Load(out error).Count == 0 && error is not null, "読込側も同じbyte上限を使う必要があります。");
        Check(exact.Upsert("一件目", DetailedWipePresetScope.All, state, out _, out error),
            error ?? "上限と同じUTF-8容量を保存できません。");
        Check(File.ReadAllBytes(path).SequenceEqual(original), "境界での再保存で形式を変えてはいけません。");

        var large = new DetailedWipePresetState { CustomPathData = WipeStrokeDocumentCodec.Encode(CreateDocument(64, 512)) };
        Check(initial.Upsert("最大軌跡", DetailedWipePresetScope.All, large, out _, out error), error ?? "最大軌跡の実ファイル保存に失敗しました。");
        Check(initial.Load(out error).Single(preset => preset.Name == "最大軌跡").State.CustomPathData == large.CustomPathData && error is null,
            "最大軌跡を実ファイル経由でも復元する必要があります。");
    }

    public static void VerifyEarlyInputLimits()
    {
        var entries = Enumerable.Range(1, 101).Select(index =>
            "{\"id\":\"" + index.ToString("x8") + "-0000-0000-0000-000000000001\",\"name\":\"x\",\"state\":{\"dataSchemaVersion\":16,\"customPathData\":\"\"}}").ToArray();
        var prefix = "{\"dataSchemaVersion\":3,\"presets\":[";
        var hundred = prefix + string.Join(',', entries.Take(100)) + "]}";
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(hundred)))
            DetailedWipePresetFileGuard.Validate(stream);
        var filePath = Path.Combine(NewRoot(), "presets.json");
        var normal = new DetailedWipeUserPresetFile
        {
            Presets = Enumerable.Range(0, 100).Select(index => new DetailedWipeUserPreset
            {
                Name = "正常" + index,
                State = new DetailedWipePresetState(),
            }).ToList(),
        };
        File.WriteAllText(filePath, JsonSerializer.Serialize(normal,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var store = new DetailedWipeUserPresetStore(filePath);
        Check(store.Load(out var loadError).Count == 100 && loadError is null, "正常な100件を実際のStoreで読み込む必要があります。");
        var original = File.ReadAllBytes(filePath);
        Check(!store.Upsert("101件目", DetailedWipePresetScope.All, new DetailedWipePresetState(), out _, out _)
            && File.ReadAllBytes(filePath).SequenceEqual(original), "101件目の保存拒否でも元ファイルを保持する必要があります。");
        using (var stream = new ReadLimitedStream(Encoding.UTF8.GetBytes(prefix + string.Join(',', entries) +
                   ",\"" + new string('x', 2 * 1024 * 1024) + "\"]}"), 16 * 1024))
        {
            Reject(() => DetailedWipePresetFileGuard.Validate(stream));
            Check(stream.Position <= 16 * 1024, "101件目より後の巨大tailを読み進めてはいけません。");
        }
        foreach (var invalid in new[]
        {
            hundred.Replace("\"dataSchemaVersion\":3", "\"dataSchemaVersion\":2", StringComparison.Ordinal),
            hundred.Replace("\"dataSchemaVersion\":16", "\"dataSchemaVersion\":15", StringComparison.Ordinal),
            "{\"dataSchemaVersion\":3,\"presets\":[],\"presets\":[]}",
            "{\"\\uD800\":0}",
            prefix + "{\"id\":\"00000001-0000-0000-0000-000000000001\",\"name\":\"\\uD800\",\"state\":{}}]}",
            prefix + "{\"id\":\"00000001-0000-0000-0000-000000000001\",\"name\":\"" + new string('x', 65) + "\",\"state\":{}}]}",
            prefix + "{\"id\":\"00000001-0000-0000-0000-000000000001\",\"name\":\"x\",\"state\":{\"dataSchemaVersion\":16,\"customPathData\":\"\",\"circleDiameterPixels\":[]}}]}",
            prefix + "{\"id\":\"00000001-0000-0000-0000-000000000001\",\"name\":\"x\",\"state\":{\"dataSchemaVersion\":16,\"customPathData\":\"" + new string('x', WipeDataLimits.StrokeCharacters + 1) + "\"}}]}",
        })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(invalid));
            Reject(() => DetailedWipePresetFileGuard.Validate(stream));
        }
        using var escaped = new MemoryStream(Encoding.UTF8.GetBytes(hundred.Replace("\"name\":\"x\"", "\"name\":\"\\u65e5\"", StringComparison.Ordinal)));
        DetailedWipePresetFileGuard.Validate(escaped);
        using var bom = new MemoryStream(new byte[] { 0xef, 0xbb, 0xbf }.Concat(Encoding.UTF8.GetBytes(hundred)).ToArray());
        DetailedWipePresetFileGuard.Validate(bom);
        var invalidUtf8Prefix = Encoding.UTF8.GetBytes(prefix + "{\"id\":\"00000001-0000-0000-0000-000000000001\",\"name\":\"");
        using var invalidUtf8 = new MemoryStream(invalidUtf8Prefix.Concat(new byte[] { 0xff }).Concat(Encoding.UTF8.GetBytes("\",\"state\":{}}]}")).ToArray());
        Reject(() => DetailedWipePresetFileGuard.Validate(invalidUtf8));
    }

    public static void VerifyArrayLimitBeforeLongToken()
    {
        var entries = Enumerable.Range(1, 100).Select(index => MinimalPreset(index, "\"x\"")).ToArray();
        var hundred = "{\"dataSchemaVersion\":3,\"presets\":[" + string.Join(',', entries);
        using (var valid = new MemoryStream(Encoding.UTF8.GetBytes(hundred + new string(' ', 8193) + "\r\n\t]}")))
            DetailedWipePresetFileGuard.Validate(valid);

        foreach (var whitespace in new[] { string.Empty, "\r\n\t" + new string(' ', 4097) })
        {
            var beforeQuote = hundred + "," + whitespace;
            var q = Encoding.UTF8.GetByteCount(beforeQuote);
            var json = beforeQuote + "\"" + new string('x', 16 * 1024) + "\"]}";
            using var stream = new ReadLimitedStream(Encoding.UTF8.GetBytes(json), q + 4096);
            Reject(() => DetailedWipePresetFileGuard.Validate(stream));
            Check(stream.Position <= q + 4096, "101件目の文字列が完結するまで読み進めてはいけません。");
        }
    }

    public static void VerifyReadSanitizationCompatibility()
    {
        var root = NewRoot();
        var names = new[]
        {
            JsonSerializer.Serialize(" " + new string('x', 64) + " "),
            "\"\\u0020" + new string('x', 64) + "\\u0020\"",
            "\"\\u3000" + new string('x', 64) + "\\u3000\"",
        };
        var cases = names.Select(name => (Name: name, Expected: new string('x', 64), Number: "0"))
            .Concat(new[] { (Name: "\"overflow\"", Expected: "overflow", Number: "1e400"),
                (Name: "\"overflow\"", Expected: "overflow", Number: "-1e400") }).ToArray();
        for (var index = 0; index < cases.Length; index++)
        {
            var item = cases[index];
            var json = "{\"dataSchemaVersion\":3,\"presets\":[" + MinimalPreset(1, item.Name, item.Number) +
                "," + MinimalPreset(2, "\"normal\"") + "]}";
            var path = Path.Combine(root, index + ".json");
            File.WriteAllText(path, json);
            var before = File.ReadAllBytes(path);
            var restored = new DetailedWipeUserPresetStore(path).Load(out var error);
            Check(restored.Count == 2 && error is null, "比較元が補正して受理した現行schemaの入力を拒否してはいけません。case=" + index);
            Check(restored[0].Name == item.Expected && restored[0].State.PathSmoothing == 0 && restored[1].Name == "normal",
                "Trimと非有限値の既定値補完、他の正常な登録を維持する必要があります。");
            Check(File.ReadAllBytes(path).SequenceEqual(before) && !File.Exists(path + ".bak"),
                "読込時の補正を元ファイルやバックアップへ書き込んではいけません。");
        }

        foreach (var name in new[] { "\" " + new string('x', 65) + " \"", "\" \\uD800 \"" })
        {
            using var invalid = new MemoryStream(Encoding.UTF8.GetBytes(
                "{\"dataSchemaVersion\":3,\"presets\":[" + MinimalPreset(1, name) + "]}"));
            Reject(() => DetailedWipePresetFileGuard.Validate(invalid));
        }
    }

    private static string MinimalPreset(int index, string nameJson, string smoothing = "0") =>
        "{\"id\":\"" + index.ToString("x8") + "-0000-0000-0000-000000000001\",\"name\":" + nameJson +
        ",\"state\":{\"dataSchemaVersion\":16,\"customPathData\":" +
        JsonSerializer.Serialize("v2:{\"dataSchemaVersion\":2,\"strokes\":[]}") + ",\"pathSmoothing\":" + smoothing + "}}";

    public static void VerifyUiCandidateAndApplyResult() => RunInSta(() =>
    {
        var editor = new WipeStrokeEditorControl { EncodedDocument = WipeStrokeDocumentCodec.Encode(WipeStrokeDocument.CreateStarter()) };
        var before = editor.EncodedDocument;
        var commands = 0;
        editor.BeginEdit += (_, _) => commands++;
        Action<WipeStrokeDocument> invalid = candidate => candidate.Strokes[0].Points.AddRange(
            Enumerable.Range(0, 512).Select(_ => new WipeStrokePoint(100, 1000, 1000, 100)));
        Check(!(bool)Invoke(editor, "ApplyEdit", invalid, false)!, "上限を超える編集を拒否する必要があります。");
        Check(editor.EncodedDocument == before && commands == 0, "拒否した候補を保存値やUndoへ反映してはいけません。");
        Action<WipeStrokeDocument> valid = candidate => candidate.Strokes[0].Points[0].X = 300;
        Check((bool)Invoke(editor, "ApplyEdit", valid, false)!, "拒否後にも通常編集へ復帰する必要があります。");
        Check(WipeStrokeDocumentCodec.TryDecode(editor.EncodedDocument, out var changed) && changed.Strokes[0].Points.Count == 2 &&
            changed.Strokes[0].Points[0].X == 300, "拒否した候補の点を次の編集へ持ち越してはいけません。");
        editor.EncodedDocument = "v2:broken";
        Check(!(bool)Invoke(editor, "ApplyEdit", valid, false)! && editor.EncodedDocument == "v2:broken",
            "壊れた非空の保存値をスターターで置き換えてはいけません。");

        var store = new DetailedWipeUserPresetStore(Path.Combine(NewRoot(), "presets.json"));
        var presetEditor = new DetailedWipePresetEditorControl(store);
        var effect = new GlassWipeVideoEffect { BrushShape = GlassWipeBrushShape.Rectangle };
        var property = typeof(GlassWipeVideoEffect).GetProperty(nameof(GlassWipeVideoEffect.DetailedPresetExchange))!;
        var attribute = new DetailedWipePresetEditorAttribute();
        var itemProperty = new ItemProperty(effect, effect, property, new PropertiesCache());
        attribute.SetBindings(presetEditor, [itemProperty]);
        try
        {
            var state = new DetailedWipePresetState { CustomPathData = WipeStrokeDocumentCodec.Encode(WipeStrokeDocument.CreateEmpty()) };
            Check((bool)Invoke(presetEditor, "ApplyState", DetailedWipePresetScope.Path, state)!, "実際のYMM4 Bindingから成功結果を受け取る必要があります。");
            Check(effect.CustomPathData == state.CustomPathData && effect.BrushShape == GlassWipeBrushShape.Rectangle,
                "軌跡だけの適用とブラシ保持を維持する必要があります。");
        }
        finally { attribute.ClearBindings(presetEditor); }

        var ignoring = new IgnoringTarget { Exchange = effect.DetailedPresetExchange };
        presetEditor.SetBinding(DetailedWipePresetEditorControl.EncodedStateProperty, new Binding(nameof(IgnoringTarget.Exchange))
        {
            Source = ignoring,
            Mode = BindingMode.TwoWay,
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
        });
        Check(!(bool)Invoke(presetEditor, "ApplyState", DetailedWipePresetScope.Path, new DetailedWipePresetState())!,
            "setterへ送っただけで成功扱いしてはいけません。");
        BindingOperations.ClearAllBindings(presetEditor);

        // 適用途中の通知失敗でも、前回の成功を今回の要求へ引き継がない。
        var failedRequestId = Guid.NewGuid();
        System.ComponentModel.PropertyChangedEventHandler failNotification = (_, args) =>
        {
            if (args.PropertyName == nameof(GlassWipeVideoEffect.CustomPathData))
                throw new InvalidOperationException("検証用の通知失敗");
        };
        effect.PropertyChanged += failNotification;
        try
        {
            var request = DetailedWipePresetExchangeCodec.TryEncodeApply(DetailedWipePresetScope.Path,
                new DetailedWipePresetState(), failedRequestId, out var encodedRequest);
            Check(request, "検証用の適用要求を生成できません。");
            try { effect.DetailedPresetExchange = encodedRequest; }
            catch (InvalidOperationException failure) when (failure.Message == "検証用の通知失敗") { }
        }
        finally { effect.PropertyChanged -= failNotification; }
        Check(DetailedWipePresetExchangeCodec.TryDecode(effect.DetailedPresetExchange, out var failedResult) &&
            failedResult.RequestId == failedRequestId && failedResult.ApplySucceeded == false,
            "通知失敗した要求へ前回の成功結果を返してはいけません。");
    });

    public static void VerifyApplyUndoAndReload()
    {
        var effect = new GlassWipeVideoEffect();
        var before = effect.CustomPathData;
        var path = WipeStrokeDocumentCodec.Encode(CreateDocument(32, 512));
        var commands = new List<IUndoRedoCommand>();
        effect.UndoRedoCommandCreated += Capture;
        try
        {
            effect.DetailedPresetExchange = DetailedWipePresetExchangeCodec.EncodeApply(DetailedWipePresetScope.Path,
                new DetailedWipePresetState { CustomPathData = path });
        }
        finally { effect.UndoRedoCommandCreated -= Capture; }
        Check(effect.CustomPathData == path && commands.Count > 0, "容量反例の適用で既存のUndoを維持する必要があります。");
        foreach (var command in commands.AsEnumerable().Reverse().ToArray()) command.Undo();
        Check(effect.CustomPathData == before, "大きな軌跡もUndoで復元する必要があります。");
        foreach (var command in commands.ToArray()) command.Redo();
        Check(effect.CustomPathData == path, "大きな軌跡もRedoで復元する必要があります。");
        var restored = YmmJson.GetClone(effect);
        Check(restored?.CustomPathData == path, "YMM4の保存再読込でも軌跡を維持する必要があります。");
        void Capture(object? sender, UndoRedoEventArgs args)
        {
            if (args.Command is IUndoRedoCommand command) commands.Add(command);
        }
    }

    private static WipeStrokeDocument CreateDocument(int strokes, int points) => new()
    {
        Strokes = Enumerable.Range(0, strokes).Select(strokeIndex => new WipeStroke
        {
            Points = Enumerable.Range(0, points).Select(pointIndex => new WipeStrokePoint(
                0.10000000000000002 + pointIndex * (99d / Math.Max(1, points - 1)),
                (strokeIndex * 512 + pointIndex) % 1921,
                (strokeIndex * 512 + pointIndex) / 1921,
                0.12345678901234568 + strokeIndex)).ToList(),
        }).ToList(),
    };

    private static void CheckDocumentValues(WipeStrokeDocument expected, WipeStrokeDocument actual)
    {
        Check(expected.Strokes.Count == actual.Strokes.Count, "入力と復元後のストローク数が違います。");
        for (var strokeIndex = 0; strokeIndex < expected.Strokes.Count; strokeIndex++)
        {
            var expectedPoints = expected.Strokes[strokeIndex].Points;
            var actualPoints = actual.Strokes[strokeIndex].Points;
            Check(expectedPoints.Count == actualPoints.Count, "入力と復元後の制御点数が違います。");
            for (var pointIndex = 0; pointIndex < expectedPoints.Count; pointIndex++)
            {
                var before = expectedPoints[pointIndex];
                var after = actualPoints[pointIndex];
                Check(before.TimelinePercent == after.TimelinePercent && before.X == after.X &&
                    before.Y == after.Y && before.Contact == after.Contact,
                    $"入力の値または順序が変わりました。stroke={strokeIndex}, point={pointIndex}");
            }
        }
    }

    private static string NewRoot()
    {
        var path = Path.Combine(FindRoot(), "tmp", "preset-capacity-verification", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "YMM4GlassWipe.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("検証用リポジトリがありません。");
    }
    private static object? Invoke(object target, string name, params object[] arguments) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, arguments);
    private static void Reject(Action action)
    {
        try { action(); }
        catch (JsonException) { return; }
        throw new InvalidOperationException("不正な入力を事前検査で拒否しませんでした。");
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void RunInSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception caught) { failure = caught; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (failure is not null) throw new InvalidOperationException("プリセットUI検証に失敗しました。", failure);
    }

    public sealed class IgnoringTarget
    {
        private string _exchange = string.Empty;
        public string Exchange { get => _exchange; set { if (_exchange.Length == 0) _exchange = value; } }
    }

    private sealed class ReadLimitedStream(byte[] bytes, int maximumRead) : MemoryStream(bytes)
    {
        public override int Read(Span<byte> buffer)
        {
            if (Position >= maximumRead) throw new InvalidOperationException("拒否後のtailを読み進めました。");
            return base.Read(buffer[..Math.Min(buffer.Length, maximumRead - checked((int)Position))]);
        }
    }
}

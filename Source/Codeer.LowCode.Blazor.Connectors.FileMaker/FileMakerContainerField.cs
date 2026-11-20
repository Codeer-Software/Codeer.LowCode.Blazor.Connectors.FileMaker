using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Script;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker
{
    /// <summary>
    /// FileMaker のオブジェクトフィールドのフィールド。値 (JSON の文字) を、読んだ状態・差し替えるファイル・消す印に読み解いて画面に出す。
    /// 変更が無ければ値は読んだ文字のまま (保存で送らない)。差し替えるファイルを選べば {"Name","ContentType","Base64"}、消す印を付ければ {"Deleted":true}。
    /// </summary>
    public class FileMakerContainerField(FileMakerContainerFieldDesign design) : FieldBase<FileMakerContainerFieldDesign>(design)
    {
        /// <summary>差し替えるファイル (保存前)。</summary>
        internal sealed record PendingFile(string Name, string? ContentType, string Base64, long Size);

        FileMakerContainerFieldData _source = new();
        FileMakerContainerFieldData _current = new();
        PendingFile? _pending;
        bool _deleted;
        bool _initialized;

        public override bool IsModified => !IgnoreModification && _source.Value != _current.Value;

        //モジュールに載る前 (Module が無い) は保存済みのレコードとして扱う
        bool IsNewRecord => Module?.IsNewData == true;

        /// <summary>差し替えるファイル。無ければ null。</summary>
        internal PendingFile? Pending => _pending;

        /// <summary>消す印。</summary>
        internal bool IsDeleted => _deleted;

        /// <summary>
        /// 保存されているファイルがあるか。true / false は分かっているとき (新しいレコード = 無い・読み直さない保存の後)、
        /// null は分からないとき (一覧・詳細ではファイルがあるかを読まない)。
        /// </summary>
        internal bool? HasSavedFile => IsNewRecord ? false : ReadSaved(_source.Value).HasFile;

        /// <summary>保存されているファイルの名前 (読み直さない保存の後だけ分かる)。</summary>
        internal string? SavedFileName => IsNewRecord ? null : ReadSaved(_source.Value).Name;

        [ScriptHide]
        public override FieldDataBase? GetData() => _current;

        [ScriptHide]
        public override FieldSubmitData GetSubmitData() => new() { FieldData = IsModified ? _current : null };

        [ScriptHide]
        public override async Task InitializeDataAsync(FieldDataBase? data)
        {
            await Task.CompletedTask;
            //最初の初期化がデータなしなら何もしない。2 回目以降のデータなし (読んだレコードに列のキーが無い = 値が null) は空にする
            var first = !_initialized;
            _initialized = true;
            if (data is not FileMakerContainerFieldData src)
            {
                if (first) return;
                _source = new();
                _current = new();
                _pending = null;
                _deleted = false;
                return;
            }
            _source = src;
            SetCurrent(src);
        }

        [ScriptHide]
        public override async Task SetDataAsync(FieldDataBase? data)
        {
            if (data == _current) return;
            SetCurrent(data as FileMakerContainerFieldData);
            ClearError();
            await InvokeOnDataChangedAsync();
        }

        [ScriptHide]
        public override async Task SetDataWithoutInteractionAsync(FieldDataBase? data)
        {
            await Task.CompletedTask;
            if (data == _current) return;
            SetCurrent(data as FileMakerContainerFieldData);
        }

        void SetCurrent(FileMakerContainerFieldData? data)
        {
            _current = data?.Clone() ?? new();
            (_pending, _deleted) = ReadChange(_current.Value);
        }

        /// <summary>
        /// 保存で送った値が今の値と同じなら、保存した状態にする (読み直さない保存の後のため):
        /// 差し替えたなら「ファイルあり (名前)」、消したなら「ファイルなし」。中身は捨てる。
        /// </summary>
        [ScriptHide]
        public override void AcceptChanges(SubmitAcceptInfo info)
        {
            if (!info.TryGetSubmittedData<FileMakerContainerFieldData>(this, out var submitted) || submitted!.Value != _current.Value) return;
            if (_pending == null && !_deleted) return;
            var saved = new JsonObject { ["HasFile"] = _pending != null };
            if (_pending != null) saved["Name"] = _pending.Name;
            _current = new FileMakerContainerFieldData { Value = saved.ToJsonString() };
            _source = _current.Clone();
            _pending = null;
            _deleted = false;
            //表示が変わる (未保存の印が消える) ので描き直す。本体の軽い保存はほかのフィールドの描き直しを呼ばない
            NotifyStateChanged();
        }

        [ScriptHide]
        public override async Task<bool> ValidateInput()
        {
            if (_pending != null && Design.MaxFileSizeBytes < _pending.Size)
            {
                SetError(TooLargeMessage(_pending.Name));
                return false;
            }
            //必須は「ファイルが無いと分かっている」ときだけ止める (一覧・詳細ではファイルがあるかを読まないので、分からないときは通す)
            if (Design.IsRequired && _pending == null && (_deleted || HasSavedFile == false))
            {
                SetError(IsJapanese ? "ファイルを選んでください。" : "Select a file.");
                return false;
            }
            return await base.ValidateInput();
        }

        /// <summary>差し替えるファイルを入れる。上限を超えていれば入力エラーにして入れない (false)。</summary>
        internal async Task<bool> SetFileAsync(string name, string? contentType, byte[] content)
        {
            if (Design.MaxFileSizeBytes < content.LongLength)
            {
                SetError(TooLargeMessage(name));
                return false;
            }
            //空のファイルは入れられない (FileMaker は空の値をファイルとして受け付けない)
            if (content.LongLength == 0)
            {
                SetError(IsJapanese ? $"「{name}」は空のファイルです。" : $"'{name}' is an empty file.");
                return false;
            }
            ClearError();
            _pending = new PendingFile(name, string.IsNullOrEmpty(contentType) ? null : contentType, Convert.ToBase64String(content), content.LongLength);
            _deleted = false;
            await ApplyAsync();
            return true;
        }

        /// <summary>上限を超えたファイルを選んだことを知らせる (中身を読まずに止めるとき)。</summary>
        internal void RejectTooLarge(string name) => SetError(TooLargeMessage(name));

        /// <summary>選んだファイルを取り消す。</summary>
        internal async Task ClearPendingAsync()
        {
            if (_pending == null) return;
            _pending = null;
            await ApplyAsync();
        }

        /// <summary>消す印を付けられるか (保存済みのレコードで、ファイルが無いと分かっていない・差し替えを選んでいない)。</summary>
        internal bool CanDelete => !IsNewRecord && _pending == null && HasSavedFile != false;

        /// <summary>消す印を付ける / 外す。</summary>
        internal async Task SetDeletedAsync(bool deleted)
        {
            if (_deleted == deleted || (deleted && !CanDelete)) return;
            _deleted = deleted;
            await ApplyAsync();
        }

        /// <summary>
        /// ダウンロードの URL (アプリのルートからの相対)。保存済みのレコードで、ファイルが無いと分かっておらず、差し替え・消す印が無いときだけ。
        /// ファイルがあるかが分からないとき (一覧・詳細で読んだ直後) も出す (無ければホストの口が 404 を返す)。
        /// </summary>
        internal string? GetDownloadUrl()
        {
            if (Module == null || IsNewRecord || IsModified || _pending != null || _deleted || HasSavedFile == false) return null;
            var id = Module.GetIdText();
            if (string.IsNullOrEmpty(id)) return null;
            return FileMakerContainerFieldDesign.DownloadUrl +
                "?module=" + Uri.EscapeDataString(Module.Design.Name) +
                "&id=" + Uri.EscapeDataString(id) +
                "&field=" + Uri.EscapeDataString(Design.Name);
        }

        async Task ApplyAsync()
        {
            //差し替えも消す印も無ければ、読んだ値に戻す (変更なし = 保存で送らない)
            JsonObject? change = null;
            if (_pending != null)
            {
                change = new JsonObject { ["Name"] = _pending.Name };
                if (_pending.ContentType != null) change["ContentType"] = _pending.ContentType;
                change["Base64"] = _pending.Base64;
            }
            else if (_deleted)
            {
                change = new JsonObject { ["Deleted"] = true };
            }
            _current = new FileMakerContainerFieldData { Value = change?.ToJsonString() ?? _source.Value };
            await InvokeOnDataChangedAsync();
        }

        async Task InvokeOnDataChangedAsync()
        {
            if (Module == null || Module.IsInitializing) return;
            await Module.ExecuteScriptAsync(Design.OnDataChanged);
            await NotifyDataChangedAsync();
        }

        static JsonObject? ParseObject(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            try
            {
                return JsonNode.Parse(value) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        //読んだ値 (保存されている状態): {"HasFile":true,"Name":...} / {"HasFile":false} は分かっている、それ以外は分からない
        static (bool? HasFile, string? Name) ReadSaved(string? value)
        {
            var item = ParseObject(value);
            if (item?["HasFile"] is not JsonValue h || !h.TryGetValue<bool>(out var hasFile)) return (null, null);
            return (hasFile, hasFile ? GetString(item, "Name") : null);
        }

        //送る値 (差し替え・消す印)
        static (PendingFile? Pending, bool Deleted) ReadChange(string? value)
        {
            var item = ParseObject(value);
            if (item == null) return (null, false);
            var base64 = GetString(item, "Base64");
            if (base64 != null) return (new PendingFile(GetString(item, "Name") ?? string.Empty, GetString(item, "ContentType"), base64, Base64Length(base64)), false);
            return (null, item["Deleted"] is JsonValue d && d.TryGetValue<bool>(out var deleted) && deleted);
        }

        static string? GetString(JsonObject item, string name)
            => item[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        static long Base64Length(string base64)
            => base64.Length / 4 * 3 - (base64.EndsWith("==", StringComparison.Ordinal) ? 2 : base64.EndsWith('=') ? 1 : 0);

        internal static bool IsJapanese => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

        string TooLargeMessage(string name)
            => IsJapanese
                ? $"「{name}」は {Design.MaxFileSizeMB} MB を超えています。"
                : $"'{name}' exceeds {Design.MaxFileSizeMB} MB.";
    }
}

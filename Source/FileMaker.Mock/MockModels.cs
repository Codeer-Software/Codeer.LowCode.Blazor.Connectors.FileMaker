namespace FileMaker.Mock
{
    /// <summary>モックが受ける要求 1 つ (HTTP から切り離した形)。</summary>
    public sealed class MockRequest
    {
        public string Method { get; init; } = "GET";

        /// <summary>/fmi/odata/v4 より後ろのパスを "/" で切って、セグメントごとにデコードしたもの (例: ["Sales", "Customers('C-001')"])。</summary>
        public IReadOnlyList<string> Segments { get; init; } = Array.Empty<string>();

        /// <summary>デコードしたクエリ (同じ名前が複数あれば全部)。</summary>
        public IReadOnlyList<KeyValuePair<string, string>> Query { get; init; } = Array.Empty<KeyValuePair<string, string>>();

        /// <summary>受けたままのパスとクエリ (記録用)。</summary>
        public string PathAndQuery { get; init; } = string.Empty;

        public string? Body { get; init; }
        public string? Authorization { get; init; }
        public string? Prefer { get; init; }
        public string? IfMatch { get; init; }
        public string? Accept { get; init; }

        /// <summary>本文の Content-Type ヘッダー (無ければ null)。数字の列に文字の数を受け付けるか (IEEE754Compatible=true) を見る。</summary>
        public string? ContentType { get; init; }

        /// <summary>scheme://host[:port][/pathbase]。nextLink・Location・@odata.context の絶対 URL に使う。</summary>
        public string BaseUrl { get; init; } = "http://localhost";
    }

    /// <summary>応答 1 つ。Abort なら本文を返さずに接続を切る。</summary>
    public sealed class MockResponse
    {
        public int Status { get; init; }
        public string? Body { get; init; }
        /// <summary>バイト列の本文 (オブジェクトフィールドの $value)。あれば Body の代わりに返す (ContentType に charset を付けない)。</summary>
        public byte[]? BodyBytes { get; init; }
        public string ContentType { get; init; } = "application/json";
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Abort { get; init; }
    }

    /// <summary>受けた要求の記録。</summary>
    public sealed class MockRecordedRequest
    {
        public string Method { get; init; } = string.Empty;

        /// <summary>受けたままのパスとクエリ (URL エンコードされたまま)。</summary>
        public string PathAndQuery { get; init; } = string.Empty;

        /// <summary>/fmi/odata/v4 より後ろのデコードしたセグメント。</summary>
        public IReadOnlyList<string> Segments { get; init; } = Array.Empty<string>();

        /// <summary>デコードしたクエリ (名前 → 値。同じ名前が複数あれば最後のもの)。</summary>
        public IReadOnlyDictionary<string, string> Query { get; init; } = new Dictionary<string, string>();

        /// <summary>本文 (無ければ null)。</summary>
        public string? Body { get; init; }

        /// <summary>Prefer ヘッダー (無ければ null)。</summary>
        public string? Prefer { get; init; }

        /// <summary>If-Match ヘッダー (無ければ null)。</summary>
        public string? IfMatch { get; init; }

        /// <summary>Accept ヘッダー (無ければ null)。</summary>
        public string? Accept { get; init; }

        /// <summary>本文の Content-Type ヘッダー (無ければ null)。</summary>
        public string? ContentType { get; init; }

        public override string ToString() => $"{Method} {PathAndQuery}";
    }
}

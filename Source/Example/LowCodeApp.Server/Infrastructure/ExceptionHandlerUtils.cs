using Codeer.LowCode.Blazor;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.Jobs;
using Microsoft.AspNetCore.Diagnostics;
using System.Net;

namespace LowCodeApp.Server.Infrastructure
{
    /// <summary>
    /// 例外を利用者に返すときの方針。本体の例外 (LowCodeException。検証・楽観ロック・権限などの利用者向けの文言) はそのまま、
    /// 一意制約違反は利用者向けの文言に、それ以外 (DB の例外など。表名や値を含む) は開発時だけ原文、本番は固定の文言 + リクエスト Id (原文はログで引く)。
    /// 保存が失敗しても FileMaker に書き込み済みのレコードは取り消されないので、どのレコードが残ったかを書き添える (開発時・本番とも)。
    /// </summary>
    public static class ExceptionHandlerUtils
    {
        /// <summary>開発時か (Program.cs が入れる)。リクエストの外で動くジョブが、原文を返してよいかを決めるのに使う。</summary>
        public static bool IsDevelopment { get; set; }

        //未処理の例外 (一覧の読み出しなど)。原文は UseExceptionHandler がログに出す
        public static void UseExceptionHandlerSendToFront(this WebApplication app)
        {
            app.UseExceptionHandler(errorApp =>
            {
                errorApp.Run(async context =>
                {
                    var ex = context.Features.Get<IExceptionHandlerPathFeature>()?.Error;
                    if (ex == null) return;
                    context.Response.ContentType = "text/plain";
                    context.Response.StatusCode = (int)HttpStatusCode.InternalServerError;
                    await context.Response.WriteAsync(ToClientMessage(ex, context));
                });
            });
        }

        //保存の結果 (ModuleSubmitResult.ExceptionMessage)。保存の失敗は例外にならないので原文はここでログに出す
        public static List<ModuleSubmitResult> ToClientMessage(this List<ModuleSubmitResult> results, HttpContext context)
        {
            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(ExceptionHandlerUtils));
            foreach (var ex in results.Select(e => e.Exception).OfType<Exception>().Distinct().Where(e => !IsUserFacing(e)))
            {
                logger.LogError(ex, "Submit failed. TraceIdentifier={TraceIdentifier}", context.TraceIdentifier);
            }
            foreach (var result in results.Where(e => e.Exception != null))
            {
                result.ExceptionMessage = ToClientMessage(result.Exception!, context);
            }
            foreach (var result in results.Where(e => e.UnrevertedRecords.Count != 0 && !string.IsNullOrEmpty(e.ExceptionMessage)))
            {
                result.ExceptionMessage += " " + UnrevertedRecordsText(result.UnrevertedRecords);
            }
            return results;
        }

        //デザイナで作った Job の失敗 (画面の通知と、コマンドラインの標準エラーに出る文言)。方針は保存の失敗と同じ。
        //原文 (スクリプトの位置・DB の例外) はスクリプトの Logger の出力にある (コマンドラインは標準出力、プロセス内実行はアプリのログ)
        public static string ToClientMessage(this JobExecutionResult result)
        {
            if (result.Exception is LowCodeException) return result.Exception.Message;
            if (result.Exception != null && DbErrors.IsUniqueViolation(result.Exception)) return "同じ値のデータが既にあります。";
            if (IsDevelopment) return result.Error ?? string.Empty;
            return "ジョブでエラーが発生しました。";
        }

        //FileMaker は保存のトランザクションに入らない (1 件ずつ確定する)。失敗した保存の中で書き込み済みのレコードは残るので、確かめてもらう
        static string UnrevertedRecordsText(IEnumerable<ChangedRecord> records)
            => "次のレコードは FileMaker に書き込み済みです (取り消されません): " +
                string.Join("、", records.Select(e => $"{e.ModuleName} {e.Id} ({KindText(e.Kind)})")) + "。";

        static string KindText(ChangedRecordKind kind) => kind switch
        {
            ChangedRecordKind.Add => "追加",
            ChangedRecordKind.Update => "更新",
            ChangedRecordKind.Delete => "削除",
            ChangedRecordKind.Undelete => "削除の取り消し",
            _ => kind.ToString(),
        };

        //利用者の操作で普通に起きる失敗 (ログに残すものではない)
        static bool IsUserFacing(Exception ex) => ex is LowCodeException || DbErrors.IsUniqueViolation(ex);

        static string ToClientMessage(Exception ex, HttpContext context)
        {
            if (ex is LowCodeException) return ex.Message;
            if (DbErrors.IsUniqueViolation(ex)) return "同じ値のデータが既にあります。";
            if (context.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment()) return ex.GetMessages();
            return $"サーバーでエラーが発生しました。(Id: {context.TraceIdentifier})";
        }

        static string GetMessages(this Exception? ex)
        {
            var list = new List<string>();
            while (ex != null)
            {
                list.Add(ex.Message);
                ex = ex.InnerException;
            }
            return string.Join(Environment.NewLine, list);
        }
    }
}

using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.Repository.Match;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>モックを相手に、利用者の FileMaker のアカウントでログインを確かめる (mock-data.json の accounts)。</summary>
    public class MockAccountTest
    {
        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp() => _h = await MockHarness.StartAsync();

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        [Test]
        public async Task 正しいパスワードなら入力したアカウント名()
        {
            var result = await _h.Connection.VerifyAccountAsync("taro.yamada@example.com", "taro-password");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Succeeded));
            Assert.That(result.AccountName, Is.EqualTo("taro.yamada@example.com"));
            Assert.That(result.PrivilegeSetName, Is.Null);
            //ファイルの URL へ GET 1 回だけ
            Assert.That(_h.Mock.Requests.Select(e => (e.Method, string.Join("/", e.Segments))), Is.EqualTo(new[] { ("GET", "Sales") }));
        }

        [TestCase("taro.yamada@example.com", "wrong")]
        [TestCase("taro.yamada@example.com", "TARO-PASSWORD")]
        [TestCase("nobody@example.com", "taro-password")]
        public async Task パスワード違いと無いアカウントは401でInvalidCredentials(string account, string password)
        {
            var result = await _h.Connection.VerifyAccountAsync(account, password, "CLBIdentity");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
            //拒否されたらスクリプトは呼ばない
            Assert.That(_h.Mock.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task アカウントを返すスクリプトで名前と権限セット()
        {
            //アカウント名は大文字・小文字を区別しない (スクリプトは FileMaker に登録された名前を返す)
            var result = await _h.Connection.VerifyAccountAsync("TARO.YAMADA@example.com", "taro-password", "CLBIdentity");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Succeeded));
            Assert.That(result.AccountName, Is.EqualTo("taro.yamada@example.com"));
            Assert.That(result.PrivilegeSetName, Is.EqualTo("営業"));

            var other = await _h.Connection.VerifyAccountAsync("hanako.sato@example.com", "hanako-password", "CLBIdentity");
            Assert.That(other.AccountName, Is.EqualTo("hanako.sato@example.com"));
            Assert.That(other.PrivilegeSetName, Is.EqualTo("閲覧のみ"));
        }

        [Test]
        public async Task 無いスクリプトはFailed()
        {
            var result = await _h.Connection.VerifyAccountAsync("taro.yamada@example.com", "taro-password", "NoSuchScript");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
            Assert.That(result.Message, Does.Contain("NoSuchScript"));
        }

        [Test]
        public async Task ログインのあともデータは連携用のアカウントで読む()
        {
            await _h.Connection.VerifyAccountAsync("taro.yamada@example.com", "wrong");
            await _h.Connection.VerifyAccountAsync("taro.yamada@example.com", "taro-password", "CLBIdentity");

            var list = await _h.IO.GetListAsync(new SearchCondition("Customer"), 0);
            Assert.That(list.Items, Has.Count.EqualTo(20));
            //接続の設定は連携用のアカウントのまま
            Assert.That(_h.Connection.Settings.User, Is.EqualTo("mock_user"));
        }
    }
}

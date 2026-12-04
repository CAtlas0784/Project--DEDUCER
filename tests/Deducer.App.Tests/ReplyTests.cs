using System.Text;

namespace Deducer.App.Tests;

public class ReplyTests
{
    private static readonly byte[] Data = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();

    [Theory]
    [InlineData("bytes=0-9", 0, 10)]
    [InlineData("bytes=90-", 90, 10)]
    [InlineData("bytes=-5", 95, 5)]
    [InlineData("bytes=95-500", 95, 5)]
    [InlineData("bytes=0-0", 0, 1)]
    public void RangeReturnsThePart(string range, int start, int length)
    {
        var reply = Reply.Ranged(Data, "video/webm", range);
        Assert.Equal(206, reply.Status);
        Assert.Equal(Data.AsMemory(start, length).ToArray(), reply.Body.ToArray());
        Assert.Contains($"Content-Range: bytes {start}-{start + length - 1}/100", reply.ExtraHeaders);
    }

    [Theory]
    [InlineData("bytes=100-")]
    [InlineData("bytes=9-5")]
    public void ImpossibleRangeIsRefused(string range) => Assert.Equal(416, Reply.Ranged(Data, "video/webm", range).Status);

    [Theory]
    [InlineData(null)]
    [InlineData("items=0-1")]
    [InlineData("bytes=0-1,5-6")]
    [InlineData("bytes=x-y")]
    public void AnythingElseGetsTheWholeFile(string? range) => Assert.Equal((200, 100), (Reply.Ranged(Data, "video/webm", range).Status, Reply.Ranged(Data, "video/webm", range).Body.Length));

    [Fact] public void LongNumbersTravelAsText() => Assert.Equal("{\"a\":9007199254740993,\"b\":5}".Replace("9007199254740993", "\"9007199254740993\""),
        Encoding.UTF8.GetString(Reply.Json(new { a = 9007199254740993UL, b = 5L }).Body.Span));

    [Fact] public void StaticFilesStayInTheirFolder()
    {
        var root = Directory.CreateTempSubdirectory("deducer-static-").FullName;
        try
        {
            var dist = Directory.CreateDirectory(Path.Combine(root, "dist")).FullName;
            File.WriteAllText(Path.Combine(dist, "index.html"), "ok");
            File.WriteAllText(Path.Combine(root, "secret.json"), "no");
            Assert.Equal(200, Reply.StaticFile(dist, "").Status);
            foreach (var path in new[] { "../secret.json", "..\\secret.json", "a/../../secret.json", "/secret.json", Path.Combine(root, "secret.json"), "index.html::$DATA", "missing.js" })
                Assert.Equal(404, Reply.StaticFile(dist, path).Status);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact] public void QueryIsDecoded() => Assert.Equal("ก ข/x&y", MainForm.ParseQuery("?q=%E0%B8%81+%E0%B8%82%2Fx%26y&empty=")["q"]);
}

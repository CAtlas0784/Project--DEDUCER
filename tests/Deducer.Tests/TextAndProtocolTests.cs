using Deducer.Core.Patches;
using Deducer.Core.Protocol;

namespace Deducer.Tests;

public class TextAndProtocolTests
{
    private static string[] Apply(string[] old, IReadOnlyList<Hunk> hunks)
    {
        var result = new List<string>();
        var at = 0;
        foreach (var h in hunks)
        {
            while (at < h.OldStart - 1) result.Add(old[at++]);
            Assert.Equal(h.NewStart - 1, result.Count);
            foreach (var l in h.Lines)
            {
                if (l.Op != "+") Assert.Equal(l.Text, old[at++]);
                if (l.Op != "-") result.Add(l.Text);
            }
        }
        result.AddRange(old[at..]);
        return [.. result];
    }

    [Fact]
    public void Text_diff_rebuilds_the_new_text()
    {
        var rnd = new Random(1);
        for (var n = 0; n < 300; n++)
        {
            var a = Enumerable.Range(0, rnd.Next(40)).Select(_ => rnd.Next(6).ToString()).ToArray();
            var b = rnd.Next(2) == 0 ? Enumerable.Range(0, rnd.Next(40)).Select(_ => rnd.Next(6).ToString()).ToArray()
                : a.Where(_ => rnd.Next(8) > 0).ToArray();
            var hunks = TextDiff.Compare(string.Join('\n', a) + "\n", string.Join('\n', b) + "\n");
            if (a.Length > 0 && b.Length > 0) Assert.Equal(b, Apply(a, hunks));
        }
    }

    [Fact]
    public void Text_diff_survives_total_rewrites()
    {
        var a = Enumerable.Range(0, 3000).Select(i => "a" + i).ToArray();
        var b = Enumerable.Range(0, 3000).Select(i => "b" + i).ToArray();
        Assert.Equal(b, Apply(a, TextDiff.Compare(string.Join('\n', a), string.Join('\n', b))));
    }

    [Fact]
    public void Binary_is_not_text()
    {
        Assert.Null(TextDiff.Decode([0xC3, 0x28]));
        Assert.Null(TextDiff.Decode([65, 0, 66]));
        Assert.Equal("ab", TextDiff.Decode([0xFF, 0xFE, (byte)'a', 0, (byte)'b', 0]));
        Assert.Equal("ab", TextDiff.Decode([0xEF, 0xBB, 0xBF, (byte)'a', (byte)'b']));
    }

    [Fact]
    public void Commands_get_comments_directions_and_messages()
    {
        var commands = ProtocolIndex.Commands("""
            enum CMD_ID {
              CS_BEGIN = 0;
              // open the door
              CS_DOOR_OPEN_REQ = 10;
              SC_DOOR_OPEN_RSP = 11; // answer
              CS_REQ_BOX_LIST = 12;
              SC_NTF_PLAIN = 13 [deprecated = true];
              PLAIN_ODD = 14;
            }
            """, ["CS_Door_Open_Req", "SC_DoorOpen_Rsp", "CS_Box_List_Req", "SC_Plain"]);
        Assert.Equal([0, 10, 11, 12, 13, 14], commands.Select(c => c.Id));
        Assert.Equal(new Command(10, "CS_DOOR_OPEN_REQ", "CS", "open the door", "CS_Door_Open_Req", "name"), commands[1]);
        Assert.Equal(new Command(11, "SC_DOOR_OPEN_RSP", "SC", "answer", "SC_DoorOpen_Rsp", "name"), commands[2]);
        Assert.Equal(("CS_Box_List_Req", "words"), (commands[3].Message, commands[3].Match));
        Assert.Equal(("SC_Plain", "loose"), (commands[4].Message, commands[4].Match));
        Assert.Equal(("", null), (commands[5].Direction, commands[5].Message));
    }
}

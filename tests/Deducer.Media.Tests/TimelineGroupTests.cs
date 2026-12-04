using Deducer.Media;
using Xunit;

namespace Deducer.Media.Tests;

public class TimelineGroupTests
{
    [Theory]
    [InlineData("Game/Content/ArtRes/SeqRes/Chapter007/Act001/Cut001/MainSEQ/A_MAINSEQ.uasset", "Chapter007")]
    [InlineData("Game/Content/LevelSequence/Ultimate/Hero/X/100.uasset", "Ultimate")]
    [InlineData("Game/Content/ArtRes/LevelSequenceRes/CharShow/X/Shot/A.uasset", "CharacterShow")]
    [InlineData("Game/Content/LevelSequence/CharacterShow/X/100.uasset", "CharacterShow")]
    [InlineData("Game/Content/ArtRes/CharacterCreation/Sequence/Shot001a/A.uasset", "CharacterCreation")]
    public void GroupComesFromTheFolder(string path, string group) => Assert.Equal(group, TimelineGroups.Of(path));

    [Fact]
    public void HeroScenesAreMarkedByTheirFolder()
    {
        Assert.True(TimelineGroups.IsHero("Game/Content/ArtRes/SeqRes/Chapter007/Act001/Cut001_H/MainSEQ/A_H_MAINSEQ.uasset"));
        Assert.False(TimelineGroups.IsHero("Game/Content/ArtRes/SeqRes/Chapter007/Act001/Cut001/MainSEQ/A_H.uasset"));
    }
}

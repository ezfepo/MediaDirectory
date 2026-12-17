namespace PictureDirectory.Tests;

public class ClassifierResultTests
{
    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0, 59, false)]
    [InlineData(0, 60, true)]
    [InlineData(1, 249, false)]
    [InlineData(1, 250, true)]
    [InlineData(3, 60, false)]
    public void IsFlyerOrMeme_uses_a_higher_text_threshold_when_there_are_faces(int faces, int text, bool expected) =>
        Assert.Equal(expected, new ClassifierResult(faces, text).IsFlyerOrMeme);

    [Theory]
    [InlineData(0, 19, false)]
    [InlineData(0, 20, true)]
    [InlineData(0, 59, true)]
    [InlineData(0, 60, false)] // already a flyer
    [InlineData(1, 30, false)] // faces: not in the grey zone
    public void The_text_grey_zone_is_only_for_faceless_pictures(int faces, int text, bool expected) =>
        Assert.Equal(expected, new ClassifierResult(faces, text).IsInTextGreyZone);

    [Fact]
    public void ToString_is_used_in_the_log() =>
        Assert.Equal("2 face(s), 15 text characters", new ClassifierResult(2, 15).ToString());
}

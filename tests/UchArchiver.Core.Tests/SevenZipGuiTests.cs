using UchArchiver.Core.Archive;

namespace UchArchiver.Core.Tests;

public class SevenZipGuiTests
{
    [Fact]
    public void Extract_ArgumentsExact()
    {
        var spec = SevenZipGui.Extract(@"X:\tools\7zG.exe", @"E:\Çağrı arşiv\00001.001", "pw123", @"C:\out dir");
        Assert.Equal(@"X:\tools\7zG.exe", spec.FileName);
        // No -y: 7-Zip must ask before overwriting files in the destination.
        Assert.Equal(["x", "-ppw123", @"-oC:\out dir", @"E:\Çağrı arşiv\00001.001"], spec.Arguments);
    }

    [Fact]
    public void Open_SingleArgument()
    {
        var spec = SevenZipGui.Open(@"X:\tools\7zFM.exe", @"F:\a b\00002.001");
        Assert.Equal(@"X:\tools\7zFM.exe", spec.FileName);
        Assert.Equal([@"F:\a b\00002.001"], spec.Arguments);
    }

    [Fact]
    public void ToolPaths_GuiExes_Resolve()
    {
        Assert.EndsWith("7zG.exe", ToolPaths.SevenZipGuiExe());
        Assert.EndsWith("7zFM.exe", ToolPaths.SevenZipFmExe());
        Assert.True(File.Exists(ToolPaths.SevenZipGuiExe()));
        Assert.True(File.Exists(ToolPaths.SevenZipFmExe()));
    }

    [Fact]
    public void ToolPaths_GuiExes_MissingThrow()
    {
        Assert.Throws<FileNotFoundException>(() => ToolPaths.SevenZipGuiExe(Path.GetTempPath()));
        Assert.Throws<FileNotFoundException>(() => ToolPaths.SevenZipFmExe(Path.GetTempPath()));
    }
}

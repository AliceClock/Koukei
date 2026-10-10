namespace Koukei.Core.Tests;

public sealed class PathNormalizerTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NormalizeNullable_returns_null_for_missing_paths(string? path)
    {
        Assert.Null(PathNormalizer.NormalizeNullable(path));
    }

    [Fact]
    public void Normalize_treats_whitespace_and_trailing_separators_as_the_same_local_path()
    {
        var path = Path.Combine(Path.GetTempPath(), "Koukei.Tests", "Media");

        var normalized = PathNormalizer.Normalize(path);
        var padded = PathNormalizer.Normalize($"  {path}{Path.DirectorySeparatorChar}  ");

        Assert.Equal(normalized, padded);
        Assert.Equal(normalized, PathNormalizer.NormalizeNullable(path));
    }

    [Fact]
    public void Normalize_treats_remote_uri_case_and_trailing_slash_as_the_same_identity()
    {
        var normalized = PathNormalizer.Normalize("https://example.test/library/movie");

        Assert.Equal(
            normalized,
            PathNormalizer.Normalize(" HTTPS://EXAMPLE.TEST/library/movie/ "));
    }
}

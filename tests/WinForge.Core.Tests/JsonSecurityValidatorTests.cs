using System.Text;
using WinForge.Core.Security;

namespace WinForge.Core.Tests;

public sealed class JsonSecurityValidatorTests
{
    [Theory]
    [InlineData("""{"a":1,"a":2}""")]
    [InlineData("""{"outer":{"nested":1,"nested":2}}""")]
    [InlineData("""{"items":[{"id":1,"id":2}]}""")]
    [InlineData("""{"k\u0065yId":"abc","keyId":"def"}""")]
    [InlineData("{malformed")]
    [InlineData("""{"a":{"b":{"c":1}}}""")]
    public void HasDuplicatePropertyNames_ReturnsTrueOnDuplicatesOrInvalidDepth(string json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        Assert.True(JsonSecurityValidator.HasDuplicatePropertyNames(bytes, maxDepth: 2));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HasDuplicatePropertyNames_RejectsInvalidUtf8InNamesAndValues(bool inPropertyName)
    {
        byte[] bytes = inPropertyName
            ? [.. "{\""u8, 0xc3, .. "\":0}"u8]
            : [.. "{\"key\":\""u8, 0xc3, .. "\"}"u8];

        Assert.True(JsonSecurityValidator.HasDuplicatePropertyNames(bytes, maxDepth: 8));
    }

    [Theory]
    [InlineData("""{"\uD800":0}""")]
    [InlineData("""{"key":"\uD800"}""")]
    [InlineData("""{"\uDC00":0}""")]
    [InlineData("""{"key":"\uDC00"}""")]
    public void HasDuplicatePropertyNames_RejectsUnpairedSurrogatesInNamesAndValues(string json)
    {
        Assert.True(JsonSecurityValidator.HasDuplicatePropertyNames(Encoding.UTF8.GetBytes(json), maxDepth: 8));
    }

    [Fact]
    public void HasDuplicatePropertyNames_AcceptsValidSurrogatePairsInNamesAndValues()
    {
        Assert.False(JsonSecurityValidator.HasDuplicatePropertyNames(
            """{"\uD83D\uDE00":"\uD83D\uDE00","label":"café"}"""u8, maxDepth: 8));
    }

    [Fact]
    public void HasDuplicatePropertyNames_HandlesBomAndDistinctKeysAcrossArrayObjects()
    {
        byte[] bomPlusValid = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes("""{"items":[{"id":1,"name":"a"},{"id":2,"name":"b"}],"outer":"ok"}""")];
        Assert.False(JsonSecurityValidator.HasDuplicatePropertyNames(bomPlusValid, maxDepth: 8));
    }
}

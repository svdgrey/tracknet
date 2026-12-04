using Microsoft.Extensions.Configuration;
using TrackNet.Api.Monitoring;
using Xunit;
namespace TrackNet.Api.Tests;
public sealed class MapSourcesTests
{
    private static Dictionary<string,string?> Values()=>new(){
        ["Map:Sources:0:Id"]="osm",["Map:Sources:0:Name"]="OSM",["Map:Sources:0:Url"]="https://{s}.example.org/{z}/{x}/{y}.png",
        ["Map:Sources:1:Id"]="local",["Map:Sources:1:Name"]="Local",["Map:Sources:1:Url"]="/tiles/{z}/{x}/{y}.png"};
    private static IConfiguration Config(Dictionary<string,string?> values)=>new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    [Fact] public void FirstSourceIsMainAndOthersAreTransparentByDefault()
    {var result=MapSources.Read(Config(Values()));Assert.Equal("osm",result.DefaultSource);Assert.True(result.Sources[0].Main);Assert.False(result.Sources[1].Main);Assert.Equal(.5,result.Sources[1].Opacity);}
    [Fact] public void MainIsExplicitAndDisabledSourcesAreExcluded()
    {var values=Values();values["Map:Sources:1:Main"]="true";var result=MapSources.Read(Config(values));Assert.Equal("local",result.DefaultSource);Assert.Equal(1,result.Sources[1].Opacity);values["Map:Sources:1:Enabled"]="false";Assert.Single(MapSources.Read(Config(values)).Sources);}
    [Theory]
    [InlineData("Map:Sources:0:Url","javascript:alert(1)")]
    [InlineData("Map:Sources:0:Url","https://user:secret@example.org/{z}/{x}/{y}")]
    [InlineData("Map:Sources:0:Url","//example.org/{z}/{x}/{y}")]
    [InlineData("Map:Sources:1:Id","osm")]
    [InlineData("Map:Sources:1:Opacity","2")]
    [InlineData("Map:Sources:1:MaxZoom","-1")]
    public void InvalidConfigurationIsRejected(string key,string value)
    {var values=Values();values[key]=value;Assert.Throws<InvalidOperationException>(()=>MapSources.Read(Config(values)));}
    [Fact] public void TwoMainSourcesAreRejected()
    {var values=Values();values["Map:Sources:0:Main"]="true";values["Map:Sources:1:Main"]="true";Assert.Throws<InvalidOperationException>(()=>MapSources.Read(Config(values)));}
    [Fact] public void EnvironmentOverridesFileStyleConfiguration()
    {
        var prefix="TRACKNET_MAP_TEST_"+Guid.NewGuid().ToString("N")+"_";
        var key=prefix+"Map__Sources__1__Opacity";
        Environment.SetEnvironmentVariable(key,"0.75");
        try{var config=new ConfigurationBuilder().AddInMemoryCollection(Values()).AddEnvironmentVariables(prefix).Build();Assert.Equal(.75,MapSources.Read(config).Sources[1].Opacity);}
        finally{Environment.SetEnvironmentVariable(key,null);}
    }
}

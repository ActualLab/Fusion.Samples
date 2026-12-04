using System.Runtime.Serialization;
using MessagePack;

namespace Samples.HelloBlazorHybrid.Abstractions;

[DataContract, MessagePackObject]
public partial class WeatherForecast
{
    [DataMember(Order = 0), Key(0)] public DateTime Date { get; set; }
    [DataMember(Order = 1), Key(1)] public int TemperatureC { get; set; }
    [DataMember(Order = 2), Key(2)] public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);
    [DataMember(Order = 3), Key(3)] public string Summary { get; set; } = "";
}

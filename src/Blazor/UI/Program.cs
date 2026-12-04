using System.Collections.Generic;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using ActualLab.Collections;
using ActualLab.Fusion.Authentication;
using ActualLab.Trimming;
using MessagePack;
using Samples.Blazor.Abstractions;
using Samples.Blazor.UI;

// Retain serialization code that full trimming can't trace because it's reached only
// via reflection. Never runs - the branch exists so the trimmer sees the references.
if (CodeKeeper.AlwaysFalse) {
    // MemoryPack's built-in PriorityQueue<,> formatter target, initialized at startup.
    CodeKeeper.Keep<PriorityQueue<object, object>>();
    // The Authentication page lists sessions (ImmutableArray<SessionInfo>). SessionInfo.Options
    // is a typeless PropertyBag, but ActualLab.Core's module initializer already roots that one -
    // and this sample never stores option values, so no value-type formatters are needed either.
    CodeKeeper.KeepSerializable<SessionInfo>();
}

try {
    var builder = WebAssemblyHostBuilder.CreateDefault(args);
    ClientStartup.ConfigureServices(builder.Services, builder);
    var host = builder.Build();
    StaticLog.Factory = host.Services.LoggerFactory();
    await host.RunAsync();
}
catch (Exception error) {
    // WASM surfaces only the outermost exception; log the whole chain so a boot
    // failure (e.g. a type trimmed away) is diagnosable from the browser console.
    for (var e = error; e != null; e = e.InnerException)
        Console.WriteLine($"{e.GetType().FullName}: {e.Message}\n{e.StackTrace}");
    throw;
}

// MessagePack builds the formatters of a collection like ImmutableArray<SessionInfo> through reflection,
// unless its source generator prepares them: it does that for the members of [MessagePackObject] types
// (e.g. User.Claims, an ApiMap<string, string>, or ChatMessageList's collections) and for the roots declared here
[MessagePackSerializable(typeof(ImmutableArray<SessionInfo>))]
internal sealed partial class MessagePackRoots;

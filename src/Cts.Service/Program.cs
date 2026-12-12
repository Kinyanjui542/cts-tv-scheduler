using Cts.Service;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options => options.ServiceName = "CtsTvEngine");
builder.Services.Configure<CtsOptions>(builder.Configuration.GetSection("Cts"));
builder.Services.AddHostedService<EngineWorker>();

await builder.Build().RunAsync();

using DB;
using GeoLocation;
using Microsoft.EntityFrameworkCore;
using Honeypots;
using Web.Live;

var builder = WebApplication.CreateBuilder(args);


var dbconfig = builder.Configuration.GetConnectionString("DefaultConnection") ?? throw new Exception("Connection String not found");
builder.Services.AddDbContext<TrasshContext>(options =>
    options.UseNpgsql(dbconfig)
);

// Add services to the container.
builder.Services.AddControllersWithViews();
builder.Services.AddSingleton<HoneypotStatus>();
builder.Services.AddSingleton<AttemptNotifier>();
builder.Services.AddSingleton<DashboardSnapshotService>();
builder.Services.AddSingleton<LiveDashboardWebSocket>();
builder.Services.AddSingleton<GeoLookupQueue>();
// The IP2Location CSV is parsed into memory once at startup (see GeoLookupService);
// replacing the file requires a restart.
builder.Services.AddSingleton<GeoIpDbProvider>();
builder.Services.AddSingleton<AttemptLogger>();
builder.Services.AddHostedService<GeoLookupService>();
builder.Services.AddHostedService<SshHoneypotService>();
builder.Services.AddHostedService<HttpHoneypotService>();
builder.Services.AddHostedService<FtpHoneypotService>();
builder.Services.AddHostedService<TelnetHoneypotService>();
builder.Services.AddHostedService<Pop3HoneypotService>();
builder.Services.AddHostedService<SmtpHoneypotService>();
builder.Services.AddHostedService<ImapHoneypotService>();
builder.Services.AddHostedService<MqttHoneypotService>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Dashboard/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();

}

app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthorization();

app.UseWebSockets();

app.MapStaticAssets();

// Live dashboard updates over WebSockets. Registered before the catch-all MVC route
// so /dashboard/live is not matched by the controller route.
app.Map("/dashboard/live", async (HttpContext context, LiveDashboardWebSocket handler) =>
    await handler.HandleAsync(context));

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Dashboard}/{action=Index}/{id?}")
    .WithStaticAssets();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TrasshContext>();
    db.Database.Migrate();
}



app.Run();

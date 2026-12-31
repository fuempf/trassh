using DB;
using GeoLocation;
using Microsoft.EntityFrameworkCore;
using Honeypots;

var builder = WebApplication.CreateBuilder(args);


var dbconfig = builder.Configuration.GetConnectionString("DefaultConnection") ?? throw new Exception("Connection String not found");
builder.Services.AddDbContext<TrasshContext>(options =>
    options.UseNpgsql(dbconfig)
);

// Add services to the container.
builder.Services.AddControllersWithViews();
builder.Services.AddSingleton<HoneypotStatus>();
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

app.MapStaticAssets();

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

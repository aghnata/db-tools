using db_tools_be.Infrastructure;
using db_tools_be.Interfaces;
using db_tools_be.Middleware;
using db_tools_be.Services;
using db_tools_be.Services.SpOptimize;

var builder = WebApplication.CreateBuilder(args);

// ── Infrastructure ──────────────────────────────────────────────────────────
builder.Services.AddSingleton<IDbConnectionFactory, DbConnectionFactory>();

// ── SpOptimize sub-services ─────────────────────────────────────────────────
builder.Services.AddSingleton<IStaticAnalyzer,       StaticAnalyzer>();
builder.Services.AddSingleton<IMissingIndexDetector, MissingIndexDetector>();
builder.Services.AddSingleton<ISpExecutor,           SpExecutor>();

// ── Domain services ─────────────────────────────────────────────────────────
builder.Services.AddSingleton<IReadTableService,    ReadTableService>();
builder.Services.AddSingleton<IReadSpService,       ReadSpService>();
builder.Services.AddSingleton<ISpOptimizeService,   SpOptimizeService>();

builder.Services.AddControllers();
builder.Services.AddOpenApi();

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.WithOrigins("http://localhost:4200")
              .AllowAnyHeader()
              .AllowAnyMethod();
    });
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseMiddleware<GlobalExceptionMiddleware>();
app.UseCors("AllowFrontend");
app.UseHttpsRedirection();
app.MapControllers();

app.Run();

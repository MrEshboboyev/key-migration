using Microsoft.EntityFrameworkCore;
using TestMigration;
using TestMigration.KeyMigration;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();

builder.Services.AddOpenApi();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();           

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default")));

// Template-based migration strategies
builder.Services.AddUniversalKeyMigration();

// Migration Service
builder.Services.AddScoped<UsersKeyMigrationService>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger(); 
    app.UseSwaggerUI();
}

// ---- Run migration service once for testing ----
using (var scope = app.Services.CreateScope())
{
    var service = scope.ServiceProvider.GetRequiredService<UsersKeyMigrationService>();
    await service.ExecuteAsync();
}

app.MapControllers();

app.Run();

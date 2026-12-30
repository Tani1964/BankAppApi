using System.Text.Json;
using System.Text.Json.Serialization;
using BankApp.Api;
using BankApp.Api.Application;
using BankApp.Api.Http;
using BankApp.Api.Infrastructure;
using BankApp.Api.Infrastructure.Identity;
using BankApp.Domain;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = 64 * 1024; // Every request here is a small JSON object.
});

// Configuration: checked at startup, so a missing secret stops the app instead of the first login.
services.AddOptions<JwtOptions>().BindConfiguration(JwtOptions.Section).ValidateDataAnnotations().ValidateOnStart();
services.AddOptions<PinOptions>().BindConfiguration(PinOptions.Section).ValidateDataAnnotations().ValidateOnStart();
services.AddOptions<RateLimitOptions>().BindConfiguration(RateLimitOptions.Section).ValidateDataAnnotations().ValidateOnStart();
services.AddSingleton(TimeProvider.System);

// Persistence
services.AddDbContext<BankDbContext>((provider, options) =>
    options.UseNpgsql(provider.GetRequiredService<IConfiguration>().GetConnectionString("Bank")));
services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

// Identity and tokens
services.AddIdentityCore<AppUser>(options =>
    {
        // Length matters more than forced symbols, which mostly produce "Password1!".
        options.Password.RequiredLength = 10;
        options.Password.RequiredUniqueChars = 5;
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.User.RequireUniqueEmail = true;
        options.User.AllowedUserNameCharacters += "!#$%&'*/=?^`{|}~"; // Emails are user names, and o'brien@ is valid.
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<BankDbContext>();

services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).Configure<IOptions<JwtOptions>>((bearer, jwt) =>
{
    bearer.MapInboundClaims = false;
    bearer.TokenValidationParameters = TokenService.ValidationParameters(jwt.Value);
    bearer.Events = new JwtBearerEvents { OnTokenValidated = SessionCheck.EnsureActiveAsync };
});

// Every endpoint needs a login unless it is marked [AllowAnonymous].
services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

// Application
services.AddSingleton<TokenService>();
services.AddScoped<IAuthService, AuthService>();
services.AddScoped<IPinService, PinService>();
services.AddScoped<IAccountService, AccountService>();
services.AddScoped<IPaymentService, PaymentService>();
services.AddScoped<IReconciliationService, ReconciliationService>();
services.AddScoped<IAdminService, AdminService>();
services.AddScoped<DemoData>();

// HTTP
services.AddControllers().AddJsonOptions(options =>
{
    AddEnumConverters(options.JsonSerializerOptions);

    // An unknown property such as "balance" is an error rather than something silently ignored.
    options.JsonSerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
});
services.ConfigureHttpJsonOptions(options => AddEnumConverters(options.SerializerOptions)); // Used by the OpenAPI document.
services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
{
    context.ProblemDetails.Instance = context.HttpContext.Request.Path;
    context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.TraceIdentifier;
    context.ProblemDetails.Extensions.Remove("traceId");
});
services.AddExceptionHandler<ApiExceptionHandler>();
services.AddRateLimiter(RateLimits.Configure);
services.AddOpenApi("v1", OpenApiSetup.Configure);

var app = builder.Build();

if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Bank")))
{
    throw new InvalidOperationException("Set ConnectionStrings:Bank (or ConnectionStrings__Bank) to a PostgreSQL connection string.");
}

if (await CommandLine.TryRunAsync(args, app)) return;

if (app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Database:PrepareOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<BankDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<DemoData>().SeedAsync();
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.Use((context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.CacheControl = "no-store"; // Balances don't belong in any cache.
    return next(context);
});

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

if (app.Environment.IsDevelopment())
{
    // Before authorization, which would otherwise ask for a login just to see the page.
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "BankApp API v1"));
}

app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.MapControllers();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous().DisableRateLimiting();
app.MapHealthChecks("/health/ready").AllowAnonymous().DisableRateLimiting();

app.Run();

static void AddEnumConverters(JsonSerializerOptions options)
{
    // The first match wins: currency codes keep their capitals, everything else is camelCase.
    options.Converters.Add(new JsonStringEnumConverter<Currency>(namingPolicy: null, allowIntegerValues: false));
    options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
}

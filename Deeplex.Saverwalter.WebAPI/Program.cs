// Copyright (c) 2023-2024 Henrik S. Gaßmann, Kai Lawrence
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
//
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

using System.Security.Claims;
using System.Text;
using Deeplex.Saverwalter.Model;
using Deeplex.Saverwalter.Model.Auth;
using Deeplex.Saverwalter.WebAPI.Services;
using Deeplex.Saverwalter.WebAPI.Services.Abrechnung;
using Deeplex.Saverwalter.WebAPI.Services.Buchungen;
using Deeplex.Saverwalter.WebAPI.Services.DbServices;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using OpenTelemetry.Exporter;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using SimpleInjector;
using SimpleInjector.Lifestyles;

[assembly: ApiController]

namespace Deeplex.Saverwalter.WebAPI
{
    public class Program
    {
        public readonly static string AppName = "Saverwalter";

        public static async Task Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            var container = GetServiceContainer();

            var app = Configure(builder, container);

            container.Verify();

            await ApplyMigrationsAsync(container);

            // Run DB initialisation after the host starts so that a slow or
            // temporarily unavailable database never prevents the app from
            // binding to its port and writing startup log messages.
            app.Lifetime.ApplicationStarted.Register(() =>
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await CreateRootIfNoUserExists(container);
                    }
                    catch (Exception ex)
                    {
                        // CreateRootIfNoUserExists handles watch-mode failures
                        // internally; this catches unexpected non-watch errors.
                        Console.Error.WriteLine(
                            $"Root account initialisation failed: {ex.GetBaseException().Message}");
                    }
                }));

            await app.RunAsync();
        }

        private static WebApplication Configure(WebApplicationBuilder builder, Container container)
        {
            AddServices(builder, container);

            var app = builder.Build();

            app.Services.UseSimpleInjector(container);
            // Configure the HTTP request pipeline.
            if (app.Environment.IsDevelopment())
            {
                app.UseSwagger();
                app.UseSwaggerUI();
            }

            app.UseAuthentication();
            app.UseAuthorization();

            app.MapControllers();

            var webRootPath = Path.Combine(app.Environment.ContentRootPath, "wwwroot");
            if (Directory.Exists(webRootPath))
            {
                app.UseStaticFiles();
                app.MapFallbackToFile("index.html");
            }

            return app;
        }

        private static void AddServices(WebApplicationBuilder builder, Container container)
        {
            if (Environment.GetEnvironmentVariable("OTEL_ENDPOINT") is string otel_endpoint)
            {
                builder.Services.AddOpenTelemetry()
                    .WithTracing(tracerProviderBuilder => tracerProviderBuilder
                    .AddSource(AppName)
                    .AddOtlpExporter(opt =>
                    {
                        opt.Endpoint = new Uri(otel_endpoint);
                        opt.Protocol = OtlpExportProtocol.Grpc;
                    })
                    .SetResourceBuilder(ResourceBuilder.CreateDefault().AddService(serviceName: AppName))
                    .AddHttpClientInstrumentation()
                    .AddAspNetCoreInstrumentation()
                    .AddSqlClientInstrumentation());
            }

            builder.Services.AddControllers(options =>
            {
                options.Filters.Add(new AuthorizeFilter("RequireAuthenticatedUser"));
            });
            // Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddHttpClient();
            builder.Services.AddSwaggerGen();
            builder.Services.AddSingleton<IHostedService>(sp =>
                new SollstellungHintergrunddienst(container, sp.GetRequiredService<ILogger<SollstellungHintergrunddienst>>()));
            builder.Services.AddSimpleInjector(container, options =>
            {
                options.AddAspNetCore().AddControllerActivation();
            });

            builder.Services.AddAuthentication("TokenAuthentication")
                .AddScheme<AuthenticationSchemeOptions, TokenAuthenticationHandler>("TokenAuthentication", null);

            builder.Services.AddAuthorization(options =>
            {
                options.AddPolicy("RequireAuthenticatedUser", policy =>
                {
                    policy.AddAuthenticationSchemes("TokenAuthentication");
                    policy.RequireAuthenticatedUser();
                });

                options.AddPolicy("RequireAdmin", policy =>
                {
                    policy.RequireClaim(ClaimTypes.Role, [UserRole.Admin.ToString()]);
                });

                options.AddPolicy("RequireOwner", policy =>
                {
                    policy.RequireClaim(ClaimTypes.Role, [UserRole.Owner.ToString(), UserRole.Admin.ToString()]);
                });
            });

            builder.Services.AddTransient(c => container.GetInstance<TokenService>());
            builder.Services.AddTransient(c => container.GetInstance<SaverwalterContext>());
            builder.Services.AddSingleton<IAuthorizationHandler, AbrechnungsresultatPermissionHandler>();
            // Handlers that read the DbContext must be scoped (ctx is scoped).
            builder.Services.AddScoped<IAuthorizationHandler, GaragePermissionHandler>();
            builder.Services.AddScoped<IAuthorizationHandler, GarageVertragPermissionHandler>();
            builder.Services.AddSingleton<IAuthorizationHandler, WohnungPermissionHandler>();
            builder.Services.AddSingleton<IAuthorizationHandler, AdressePermissionHandler>();
            builder.Services.AddScoped<IAuthorizationHandler, KontaktPermissionHandler>();
            builder.Services.AddSingleton<IAuthorizationHandler, MietminderungPermissionHandler>();
            builder.Services.AddScoped<IAuthorizationHandler, TransaktionPermissionHandler>();
            builder.Services.AddSingleton<IAuthorizationHandler, UmlagePermissionHandler>();
            builder.Services.AddSingleton<IAuthorizationHandler, UmlagenPermissionHandler>();
            builder.Services.AddSingleton<IAuthorizationHandler, UmlagetypPermissionHandler>();
            builder.Services.AddSingleton<IAuthorizationHandler, VertragPermissionHandler>();
            builder.Services.AddSingleton<IAuthorizationHandler, VertragVersionPermissionHandler>();
            builder.Services.AddSingleton<IAuthorizationHandler, WohnungenPermissionHandler>();
            builder.Services.AddSingleton<IAuthorizationHandler, WohnungVersionPermissionHandler>();
            builder.Services.AddSingleton<IAuthorizationHandler, UmlageVersionPermissionHandler>();
            builder.Services.AddSingleton<IAuthorizationHandler, HKVOPermissionHandler>();
            builder.Services.AddScoped<IAuthorizationHandler, ZaehlerPermissionHandler>();
            builder.Services.AddScoped<IAuthorizationHandler, ZaehlerstandPermissionHandler>();
        }

        private static Container GetServiceContainer()
        {
            var container = new Container();
            container.Options.DefaultScopedLifestyle = new AsyncScopedLifestyle();
            container.Register(CreateDbContextOptions, Lifestyle.Singleton);
            container.Register<SaverwalterContext>(Lifestyle.Scoped);

            container.Register<AbrechnungsresultatDbService>(Lifestyle.Scoped);
            container.Register<AdresseDbService>(Lifestyle.Scoped);
            container.Register<BetriebskostenrechnungBuchungsService>(Lifestyle.Scoped);
            container.Register<BetriebskostenrechnungDbService>(Lifestyle.Scoped);
            container.Register<ErhaltungsaufwendungBuchungsService>(Lifestyle.Scoped);
            container.Register<ErhaltungsaufwendungDbService>(Lifestyle.Scoped);
            container.Register<MietminderungDbService>(Lifestyle.Scoped);
            container.Register<BankkontoDbService>(Lifestyle.Scoped);
            container.Register<BuchungssatzDbService>(Lifestyle.Scoped);
            container.Register<KontaktDbService>(Lifestyle.Scoped);
            container.Register<TransaktionDbService>(Lifestyle.Scoped);
            container.Register<UmlageDbService>(Lifestyle.Scoped);
            container.Register<UmlageVersionDbService>(Lifestyle.Scoped);
            container.Register<HKVODbService>(Lifestyle.Scoped);
            container.Register<UmlagetypDbService>(Lifestyle.Scoped);
            container.Register<GarageDbService>(Lifestyle.Scoped);
            container.Register<GarageVertragDbService>(Lifestyle.Scoped);
            container.Register<VertragDbService>(Lifestyle.Scoped);
            container.Register<VertragVersionDbService>(Lifestyle.Scoped);
            container.Register<WohnungDbService>(Lifestyle.Scoped);
            container.Register<WohnungVersionDbService>(Lifestyle.Scoped);
            container.Register<ZaehlerDbService>(Lifestyle.Scoped);
            container.Register<ZaehlerstandDbService>(Lifestyle.Scoped);

            container.Register<VertragsNkAnteilDbService>(Lifestyle.Scoped);
            container.Register<TransaktionBuchungsService>(Lifestyle.Scoped);
            container.Register<StornoBuchungsService>(Lifestyle.Scoped);
            container.Register<BuchungssatzSchutzService>(Lifestyle.Scoped);
            container.Register<RueckgaengigService>(Lifestyle.Scoped);
            container.Register<MietKorrekturService>(Lifestyle.Scoped);
            container.Register<MietkontoService>(Lifestyle.Scoped);
            container.Register<SollstellungService>(Lifestyle.Scoped);
            container.Register<NebenkostenabrechnungenService>(Lifestyle.Scoped);
            container.Register<ErhaltungsaufwandService>(Lifestyle.Scoped);
            container.Register<UmlageRechnungenService>(Lifestyle.Scoped);
            container.Register<AbrechnungsresultatBuchungsService>(Lifestyle.Scoped);
            container.Register<NkAnteilBuchungsService>(Lifestyle.Scoped);
            container.Register<AbrechnungsgruppenService>(Lifestyle.Scoped);
            container.Register<AbrechnungslaufService>(Lifestyle.Scoped);
            container.Register<AbrechnungslaufPrintService>(Lifestyle.Scoped);

            container.Register<TokenService>(Lifestyle.Singleton);
            container.Register<AccountDbService>(Lifestyle.Scoped);
            container.Register<UserService>(Lifestyle.Scoped);

            return container;
        }

        private static DbContextOptions<SaverwalterContext> CreateDbContextOptions()
        {
            var databaseHost = Environment.GetEnvironmentVariable("DATABASE_HOST");
            var databasePort = Environment.GetEnvironmentVariable("DATABASE_PORT");
            var databaseName = Environment.GetEnvironmentVariable("DATABASE_NAME");
            var databaseUser = Environment.GetEnvironmentVariable("DATABASE_USER");
            var databasePass = Environment.GetEnvironmentVariable("DATABASE_PASS");

            var optionsBuilder = new DbContextOptionsBuilder<SaverwalterContext>();
            var connection = $@"Server={databaseHost}
                ;Port={databasePort}
                ;Database={databaseName}
                ;Username={databaseUser}
                ;Password={databasePass}";
            optionsBuilder.UseNpgsql(connection);

            return optionsBuilder.Options;
        }

        /// <summary>
        /// Wendet ausstehende EF-Core-Migrationen an, bevor die App Anfragen bedient.
        /// Wartet dabei auf eine beim Kaltstart noch nicht erreichbare Datenbank
        /// (transiente Verbindungsfehler werden mit Backoff wiederholt). Kann die
        /// Migration nach Ablauf des Zeitfensters nicht angewandt werden — oder schlägt
        /// sie inhaltlich fehl —, wird die Ausnahme weitergereicht (Fail-Fast).
        ///
        /// Ausnahme: eine per <c>EnsureCreated</c> erzeugte Datenbank (Test-/E2E-Seeding
        /// über InitiateTestDbs) hat das aktuelle Schema, aber KEINE Migrationshistorie.
        /// Migrate würde dort alle Migrationen für schon existierende Tabellen erneut
        /// anwenden und scheitern — solche DBs werden daher übersprungen.
        /// </summary>
        private static async Task ApplyMigrationsAsync(Container container)
        {
            const int maxVersuche = 30;
            var verzoegerung = TimeSpan.FromSeconds(2);

            for (var versuch = 1; ; versuch++)
            {
                try
                {
                    await using var scope = AsyncScopedLifestyle.BeginScope(container);
                    var dbContext = container.GetInstance<SaverwalterContext>();

                    var creator = dbContext.Database.GetService<IRelationalDatabaseCreator>();
                    var hatTabellen = await creator.HasTablesAsync();
                    var angewandt = await dbContext.Database.GetAppliedMigrationsAsync();
                    if (hatTabellen && !angewandt.Any())
                    {
                        // Schema per EnsureCreated angelegt (keine Historie) — nicht migrieren.
                        return;
                    }

                    await dbContext.Database.MigrateAsync();
                    return;
                }
                catch (Exception ex) when (versuch < maxVersuche)
                {
                    Console.Error.WriteLine(
                        $"Datenbank noch nicht bereit für Migration (Versuch {versuch}/{maxVersuche}): "
                        + $"{ex.GetBaseException().Message}");
                    await Task.Delay(verzoegerung);
                }
            }
        }

        private static async Task CreateRootIfNoUserExists(Container container)
        {
            try
            {
                await using (AsyncScopedLifestyle.BeginScope(container))
                {
                    var dbContext = container.GetInstance<SaverwalterContext>();

                    if (await dbContext.UserAccounts.CountAsync() > 0)
                    {
                        return;
                    }

                    var rootPassword = Environment.GetEnvironmentVariable("WALTER_PASSWORD");
                    if (string.IsNullOrEmpty(rootPassword))
                    {
                        return;
                    }

                    // either create the account _and_ associate a password or do nothing
                    using var tx = await dbContext.Database.BeginTransactionAsync();

                    var userService = container.GetInstance<UserService>();
                    var rootAccount = await userService.CreateUserAccount("root", "root");
                    rootAccount.Role = UserRole.Admin;
                    await userService.UpdateUserPassword(rootAccount, Encoding.UTF8.GetBytes(rootPassword));

                    await tx.CommitAsync();
                }
            }
            catch (Exception ex) when (IsWatchMode())
            {
                Console.Error.WriteLine($"Skipping root account bootstrap in watch mode: {ex.GetBaseException().Message}");
            }
        }

        private static bool IsWatchMode() =>
            string.Equals(Environment.GetEnvironmentVariable("DOTNET_WATCH"), "1", StringComparison.Ordinal);

    }
}

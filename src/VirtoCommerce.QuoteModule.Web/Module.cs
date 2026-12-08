using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using GraphQL;
using GraphQL.MicrosoftDI;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VirtoCommerce.FileExperienceApi.Core.Authorization;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.DynamicProperties;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.ExportImport;
using VirtoCommerce.Platform.Core.Jobs;
using VirtoCommerce.Platform.Core.Modularity;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.Platform.Data.Extensions;
using VirtoCommerce.Platform.Data.MySql.Extensions;
using VirtoCommerce.Platform.Data.PostgreSql.Extensions;
using VirtoCommerce.Platform.Data.SqlServer.Extensions;
using VirtoCommerce.PricingModule.Core.Model.Conditions;
using VirtoCommerce.QuoteModule.Core;
using VirtoCommerce.QuoteModule.Core.Events;
using VirtoCommerce.QuoteModule.Core.Models;
using VirtoCommerce.QuoteModule.Core.Services;
using VirtoCommerce.QuoteModule.Data.Handlers;
using VirtoCommerce.QuoteModule.Data.Jobs;
using VirtoCommerce.QuoteModule.Data.MySql;
using VirtoCommerce.QuoteModule.Data.PostgreSql;
using VirtoCommerce.QuoteModule.Data.Repositories;
using VirtoCommerce.QuoteModule.Data.Services;
using VirtoCommerce.QuoteModule.Data.SqlServer;
using VirtoCommerce.QuoteModule.Data.Validation;
using VirtoCommerce.QuoteModule.ExperienceApi;
using VirtoCommerce.QuoteModule.ExperienceApi.Aggregates;
using VirtoCommerce.QuoteModule.ExperienceApi.Authorization;
using VirtoCommerce.QuoteModule.Web.ExportImport;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.Xapi.Core.Extensions;
using VirtoCommerce.Xapi.Core.Infrastructure;

namespace VirtoCommerce.QuoteModule.Web
{
    public class Module : IModule, IExportSupport, IImportSupport, IHasConfiguration
    {
        private IApplicationBuilder _appBuilder;

        public ManifestModuleInfo ModuleInfo { get; set; }
        public IConfiguration Configuration { get; set; }

        public void Initialize(IServiceCollection serviceCollection)
        {
            serviceCollection.AddDbContext<QuoteDbContext>(options =>
            {
                var databaseProvider = Configuration.GetValue("DatabaseProvider", "SqlServer");
                var connectionString = Configuration.GetConnectionString(ModuleInfo.Id) ?? Configuration.GetConnectionString("VirtoCommerce");

                switch (databaseProvider)
                {
                    case "MySql":
                        options.UseMySqlDatabase(connectionString, typeof(MySqlDataAssemblyMarker), Configuration);
                        break;
                    case "PostgreSql":
                        options.UsePostgreSqlDatabase(connectionString, typeof(PostgreSqlDataAssemblyMarker), Configuration);
                        break;
                    default:
                        options.UseSqlServerDatabase(connectionString, typeof(SqlServerDataAssemblyMarker), Configuration);
                        break;
                }
            });

            serviceCollection.AddTransient<IQuoteRepository, QuoteRepository>();
            serviceCollection.AddTransient<Func<IQuoteRepository>>(provider => () => provider.CreateScope().ServiceProvider.GetRequiredService<IQuoteRepository>());
            serviceCollection.AddTransient<IQuoteRequestService, QuoteRequestService>();
            serviceCollection.AddTransient<IQuoteConverter, QuoteConverter>();
            serviceCollection.AddTransient<IValidator<QuoteRequest>, QuoteRequestValidator>();

            serviceCollection.AddSingleton<PriceConditionTreePrototype>();

            serviceCollection.AddTransient<IQuoteTotalsCalculator, DefaultQuoteTotalsCalculator>();
            serviceCollection.AddTransient<QuoteExportImport>();
            serviceCollection.AddTransient<LogChangesEventHandler>();
            // Not triggerable by name: this job writes audit-log rows, so a caller-supplied payload must never reach it.
            serviceCollection.AddBackgroundJob<LogEntityChangesJobHandler, LogEntityChangesJobPayload>(triggerable: false);
            serviceCollection.AddTransient<CancelQuoteEventHandler>();

            // GraphQL
            _ = new GraphQLBuilder(serviceCollection, builder =>
            {
                builder.AddSchema(serviceCollection, typeof(AssemblyMarker));
            });

            serviceCollection.AddTransient<IQuoteAggregateRepository, QuoteAggregateRepository>();
            serviceCollection.AddSingleton<IAuthorizationHandler, QuoteAuthorizationHandler>();
            serviceCollection.AddSingleton<IFileAuthorizationRequirementFactory, QuoteFileAuthorizationRequirementFactory>();

            serviceCollection.AddSingleton<ScopedSchemaFactory<AssemblyMarker>>();
        }

        public void PostInitialize(IApplicationBuilder appBuilder)
        {
            _appBuilder = appBuilder;

            appBuilder.UseScopedSchema<AssemblyMarker>("quote");

            var dynamicPropertyRegistrar = appBuilder.ApplicationServices.GetRequiredService<IDynamicPropertyRegistrar>();
            dynamicPropertyRegistrar.RegisterType<QuoteRequest>();

            var settingsRegistrar = appBuilder.ApplicationServices.GetRequiredService<ISettingsRegistrar>();
            settingsRegistrar.RegisterSettings(ModuleConstants.Settings.AllSettings, ModuleInfo.Id);
            settingsRegistrar.RegisterSettingsForType(ModuleConstants.Settings.StoreLevelSettings, nameof(Store));

            var permissionsRegistrar = appBuilder.ApplicationServices.GetRequiredService<IPermissionsRegistrar>();
            permissionsRegistrar.RegisterPermissions(ModuleInfo.Id, "Quotes", ModuleConstants.Security.Permissions.AllPermissions);

            appBuilder.RegisterEventHandler<QuoteRequestChangeEvent, LogChangesEventHandler>();
            appBuilder.RegisterEventHandler<QuoteRequestChangeEvent, CancelQuoteEventHandler>();

            using var serviceScope = appBuilder.ApplicationServices.CreateScope();
            var databaseProvider = Configuration.GetValue("DatabaseProvider", "SqlServer");
            var dbContext = serviceScope.ServiceProvider.GetRequiredService<QuoteDbContext>();
            if (databaseProvider == "SqlServer")
            {
                dbContext.Database.MigrateIfNotApplied(MigrationName.GetUpdateV2MigrationName(ModuleInfo.Id));
            }
            dbContext.Database.Migrate();
        }

        public void Uninstall()
        {
            // Method intentionally left empty.
        }

        public async Task ExportAsync(Stream outStream, ExportImportOptions options, Action<ExportImportProgressInfo> progressCallback, CancellationToken cancellationToken)
        {
            await _appBuilder.ApplicationServices.GetRequiredService<QuoteExportImport>().DoExportAsync(outStream,
                progressCallback, cancellationToken);
        }

        public async Task ImportAsync(Stream inputStream, ExportImportOptions options, Action<ExportImportProgressInfo> progressCallback, CancellationToken cancellationToken)
        {
            await _appBuilder.ApplicationServices.GetRequiredService<QuoteExportImport>().DoImportAsync(inputStream,
              progressCallback, cancellationToken);
        }
    }
}

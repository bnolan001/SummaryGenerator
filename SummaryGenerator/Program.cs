using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Serilog;
using SummaryGenerator.Data;
using SummaryGenerator.Models;
using SummaryGenerator.Repositories.Documents;
using SummaryGenerator.Repositories.HuggingFace;
using SummaryGenerator.Services;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    Log.Information("Starting SummaryGenerator");

    var builder = WebApplication.CreateBuilder(args);
    builder.Configuration.AddEnvironmentVariables();
    LogPathResolver.AnchorFileSinkPaths(builder.Configuration, builder.Environment.ContentRootPath);

    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext());

    // Add services to the container.
    builder.Services.AddRazorPages();
    builder.Services.Configure<ModelsOptions>(builder.Configuration.GetSection(ModelsOptions.SectionName));
    builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.SectionName));
    builder.Services.Configure<QueueOptions>(builder.Configuration.GetSection(QueueOptions.SectionName));
    builder.Services.Configure<HuggingFaceOptions>(builder.Configuration.GetSection(HuggingFaceOptions.SectionName));
    builder.Services.Configure<SummarizationOptions>(builder.Configuration.GetSection(SummarizationOptions.SectionName));
    builder.Services.Configure<UploadOptions>(builder.Configuration.GetSection(UploadOptions.SectionName));
    builder.Services.Configure<DatabaseOptions>(builder.Configuration.GetSection(DatabaseOptions.SectionName));
    builder.Services.AddScoped<IProgress, ProgressReporter>();
    builder.Services.AddHttpClient<IHuggingFaceRepository, HuggingFaceRepository>();
    builder.Services.AddSingleton<IHardwareProfileService, HardwareProfileService>();
    builder.Services.AddSingleton<IPdfTextExtractor, PdfTextExtractor>();
    builder.Services.AddSingleton<ILlamaSharpSummarizer, LlamaSharpSummarizer>();
    builder.Services.AddSingleton<IMarkdownOutputWriter, MarkdownOutputWriter>();
    builder.Services.AddSingleton<IPromptProfileStore, PromptProfileStore>();
    builder.Services.AddSingleton<IAudioGenerator, SystemSpeechAudioGenerator>();
    builder.Services.AddSingleton<IDocumentChangeNotifier, DocumentChangeNotifier>();
    builder.Services.AddSingleton<IProcessingQueue, QueueProcessor>();
    builder.Services.AddHostedService(provider => (QueueProcessor)provider.GetRequiredService<IProcessingQueue>());

    builder.Services.AddDbContextFactory<SummaryGeneratorDbContext>((serviceProvider, options) =>
    {
        var databaseOptions = serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<DatabaseOptions>>().Value;
        var environment = serviceProvider.GetRequiredService<IWebHostEnvironment>();
        var sqlitePath = Path.IsPathRooted(databaseOptions.SqlitePath)
            ? databaseOptions.SqlitePath
            : Path.Combine(environment.ContentRootPath, databaseOptions.SqlitePath);
        Directory.CreateDirectory(Path.GetDirectoryName(sqlitePath)!);
        options.UseSqlite($"Data Source={sqlitePath}");
    });
    builder.Services.AddSingleton<IDocumentRepository, DocumentRepository>();

    var app = builder.Build();

    // Detect hardware eagerly so the recommended inference parameters are logged at
    // startup, before any summarization task runs.
    app.Services.GetRequiredService<IHardwareProfileService>().GetPlan();

    // Ensure the SQLite database and schema exist before any request or queued task needs it.
    using (var dbContext = app.Services.GetRequiredService<IDbContextFactory<SummaryGeneratorDbContext>>().CreateDbContext())
    {
        dbContext.Database.EnsureCreated();
    }

    // Configure the HTTP request pipeline.
    if (!app.Environment.IsDevelopment())
    {
        app.UseExceptionHandler("/Error");
        // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
        app.UseHsts();
    }

    app.UseHttpsRedirection();

    app.UseRouting();

    app.UseAuthorization();

    app.MapStaticAssets();
    app.MapRazorPages()
       .WithStaticAssets();

    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "SummaryGenerator terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}

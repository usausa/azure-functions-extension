namespace AzureFunctionsExtension.Tests;

using System.Globalization;

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

public sealed class FilterResultTests
{
    private const string Head =
        """
        namespace Test;

        using System.Threading.Tasks;
        using AzureFunctionsExtension.Annotations;
        using AzureFunctionsExtension.Filters;
        using Microsoft.AspNetCore.Mvc;

        public sealed class Item
        {
            public string? Name { get; set; }
        }

        public sealed class PassFilter : IFunctionFilter
        {
            public ValueTask InvokeAsync(FunctionInvocationContext context, FunctionFilterDelegate next) => next(context);
        }

        """;

    private static string ShortCircuit(string result) =>
        $$"""
        public sealed class ResultFilter : IFunctionFilter
        {
            public ValueTask InvokeAsync(FunctionInvocationContext context, FunctionFilterDelegate next)
            {
                context.Result = {{result}};
                return ValueTask.CompletedTask;
            }
        }

        """;

    [Theory]
    [InlineData("IActionResult", "new StatusCodeResult(401)", "401")]
    [InlineData("IActionResult", "null", "500 logged")]
    [InlineData("IActionResult", "\"text\"", "500 logged")]
    [InlineData("IActionResult", "new Item()", "500 logged")]
    [InlineData("Item", "new Item()", "500 logged")]
    [InlineData("void", "\"text\"", "500 logged")]
    public async Task HttpFunctionReturnsShortCircuitResult(string returnType, string result, string expected)
    {
        var source = Head + ShortCircuit(result) + $$"""
            [AzureFunction]
            [Filter<ResultFilter>]
            public sealed partial class Function
            {
                [HttpEndpoint("get", "a")]
                public {{returnType}} Get() => throw new System.NotSupportedException();
            }
            """;

        Assert.Equal(expected, await RunAsync(source));
    }

    [Theory]
    [InlineData("", "IActionResult?", "null", "500 logged")]
    [InlineData("[Filter<PassFilter>]", "IActionResult?", "null", "500 logged")]
    [InlineData("", "Item?", "null", "200")]
    [InlineData("[Filter<PassFilter>]", "Item?", "null", "200")]
    public async Task HttpFunctionReturnsOwnResultWithAndWithoutFilter(string filter, string returnType, string result, string expected)
    {
        var source = Head + $$"""
            [AzureFunction]
            {{filter}}
            public sealed partial class Function
            {
                [HttpEndpoint("get", "a")]
                public {{returnType}} Get() => {{result}};
            }
            """;

        Assert.Equal(expected, await RunAsync(source));
    }

    private static async Task<string> RunAsync(string source)
    {
        var assembly = CompilationHelper.LoadAssembly(source);
        var services = HandlerTestHost.CreateServices(x => x.AddSingleton<ILoggerProvider>(_ => new RecordingLoggerProvider()));
        var logger = services.GetServices<ILoggerProvider>().OfType<RecordingLoggerProvider>().Single();
        var request = HandlerTestHost.CreateRequest(services);
        var context = new FakeFunctionContext(services, "Test.Function.Get_Handler");

        IActionResult? result = null;
        var exception = await Record.ExceptionAsync(async () => result = await CompilationHelper.InvokeAsync(assembly, "Get_Handler", request, context).ConfigureAwait(false)).ConfigureAwait(false);
        var outcome = exception is not null
            ? "throws " + exception.GetType().Name
            : result is null
                ? "null"
                : HandlerTestHost.StatusOf(result)?.ToString(CultureInfo.InvariantCulture) ?? result.GetType().Name;
        return logger.Errors > 0 ? outcome + " logged" : outcome;
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider, ILogger
    {
        public int Errors { get; private set; }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                Errors++;
            }
        }

        public void Dispose()
        {
        }
    }
}

using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ReSight.AspNetCore;

internal sealed class RequestExceptions : IDeveloperPageExceptionFilter, IExceptionFilter, IOrderedFilter
{
    // MVC unwinds exception filters in reverse order. Observe before a handler clears the exception.
    public int Order => int.MaxValue;

    public Task HandleExceptionAsync(ErrorContext context, Func<ErrorContext, Task> next)
    {
        Observe(context.Exception);
        return next(context);
    }

    public void OnException(ExceptionContext context) => Observe(context.Exception);

    private static void Observe(Exception exception)
    {
        if (RequestSession.Current.Value is { Closed: false } session)
            session.ExceptionType ??= TypeName(exception);
    }

    internal static string TypeName(Exception exception)
    {
        var type = exception.GetType();
        if (type.IsGenericType) type = type.GetGenericTypeDefinition();
        return Data.Limit(type.FullName ?? type.Name, 256);
    }

    // Only CLR type metadata reaches storage. Summaries never depend on the thrown message or its arguments.
    internal static string Summary(string type) => type switch
    {
        "System.NullReferenceException" => "Object reference not set to an instance of an object.",
        "System.ArgumentNullException" => "A required argument was null.",
        "System.ArgumentOutOfRangeException" => "An argument was outside the allowed range.",
        "System.ArgumentException" => "An argument was invalid.",
        "System.InvalidOperationException" => "The operation could not run in the current state.",
        "System.TimeoutException" => "The operation timed out.",
        "System.OperationCanceledException" or "System.Threading.Tasks.TaskCanceledException" => "The operation was canceled.",
        "System.Collections.Generic.KeyNotFoundException" => "A requested key was missing.",
        "System.Net.Http.HttpRequestException" => "An outbound HTTP request failed.",
        "Microsoft.Data.SqlClient.SqlException" => "SQL Server reported a database error.",
        "Npgsql.PostgresException" or "Npgsql.NpgsqlException" => "PostgreSQL reported a database error.",
        "System.Text.Json.JsonException" => "JSON processing failed.",
        "Microsoft.AspNetCore.Http.BadHttpRequestException" => "The server could not process the HTTP request.",
        _ => "The service encountered an exception while processing the request."
    };
}

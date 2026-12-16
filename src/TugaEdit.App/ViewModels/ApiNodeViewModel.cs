using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using TugaEdit.Core.Api;

namespace TugaEdit.App.ViewModels;

/// <summary>A node of the API page: a collection (with its requests) or a request.</summary>
public sealed partial class ApiNodeViewModel : ViewModelBase
{
    private ApiNodeViewModel(MainWindowViewModel owner, ApiCollection collection, ApiEndpoint? endpoint)
    {
        Owner = owner;
        Collection = collection;
        Endpoint = endpoint;
    }

    public MainWindowViewModel Owner { get; }
    public ApiCollection Collection { get; }

    /// <summary>Null for a collection node.</summary>
    public ApiEndpoint? Endpoint { get; }

    public ObservableCollection<ApiNodeViewModel> Children { get; } = [];

    [ObservableProperty] private bool _isExpanded;

    public bool IsCollection => Endpoint is null;
    public bool IsRequest => Endpoint is not null;

    public string Name => Endpoint is { } e ? (e.Request.Name.Length > 0 ? e.Request.Name : ApiText.DisplayPath(e.Request.Url)) : Collection.Name;

    public string Method => Endpoint?.Request.Method ?? "";

    /// <summary>Short method label for the list ("DEL" for DELETE, "OPT"…).</summary>
    public string MethodShort => Method switch
    {
        "DELETE" => "DEL",
        "OPTIONS" => "OPT",
        "PATCH" => "PTCH",
        _ => Method,
    };

    public IBrush MethodBrush => ApiColors.Method(Method);

    /// <summary>Folder inside the collection, or the number of requests of a collection.</summary>
    public string Detail => Endpoint is { } e ? e.Folder : Collection.Endpoints.Count.ToString();

    public string ToolTip => Endpoint is { } e
        ? $"{e.Request.Method} {e.Request.Url}" + (e.Folder.Length > 0 ? "\n" + e.Folder : "")
        : Collection.File;

    public static ApiNodeViewModel ForCollection(MainWindowViewModel owner, ApiCollection collection, string filter, bool expanded)
    {
        var node = new ApiNodeViewModel(owner, collection, null) { IsExpanded = expanded || filter.Length > 0 };
        foreach (var e in collection.Endpoints.Where(e => Matches(e, filter)))
            node.Children.Add(new ApiNodeViewModel(owner, collection, e));
        return node;
    }

    private static bool Matches(ApiEndpoint e, string filter)
    {
        if (filter.Length == 0) return true;
        var r = e.Request;
        return r.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
               || r.Url.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
               || e.Folder.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
               || r.Method.Equals(filter, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Colours of HTTP methods, statuses and environments.</summary>
public static class ApiColors
{
    public static IBrush Method(string method) => new SolidColorBrush(method.ToUpperInvariant() switch
    {
        "GET" => Color.Parse("#2EA043"),
        "POST" => Color.Parse("#D29922"),
        "PUT" => Color.Parse("#3B82F6"),
        "PATCH" => Color.Parse("#8E6CC9"),
        "DELETE" => Color.Parse("#D13438"),
        _ => Color.Parse("#8A8A8A"),
    });

    public static IBrush Status(int status) => new SolidColorBrush(status switch
    {
        >= 200 and < 300 => Color.Parse("#2EA043"),
        >= 300 and < 400 => Color.Parse("#3B82F6"),
        >= 400 and < 500 => Color.Parse("#D29922"),
        _ => Color.Parse("#D13438"),
    });

    public static IBrush Environment(string? color) =>
        new SolidColorBrush(color is { Length: > 0 } && Color.TryParse(color, out var c) ? c : Color.Parse("#6E7681"));
}

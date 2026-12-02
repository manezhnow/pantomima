using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace PantomimaWpfTestApp;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

public sealed class RelayCommand(Action<object?> execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute(parameter);
}

public sealed record Order(int Id, string Customer, decimal Amount, string State);

public sealed class MainViewModel : ObservableObject
{
    public const int OrderCount = 5000;
    public const int CatalogCount = 1500;
    public static readonly string[] Customers = ["Ivanov", "Petrova", "Smith", "Garcia", "Müller", "Rossi", "Tanaka", "Kowalski"];

    private string _text = "";
    private string _status = "Ready";
    private bool _canPublish;
    private bool _wordWrap;
    private string? _fruit;
    private string _size = "Small";
    private double _volume = 20;
    private string _customer = "";
    private string _ordersStatus = "Loading orders…";
    private ObservableCollection<Order> _orders = [];

    public MainViewModel()
    {
        SaveCommand = new RelayCommand(_ => Status = "Saved: " + Text);
        PublishCommand = new RelayCommand(_ => Status = "Published");
        MenuCommand = new RelayCommand(p => Status = "Menu: " + p);
        TileCommand = new RelayCommand(p => Status = (string)p!);
        FindCommand = new RelayCommand(_ =>
        {
            var n = Orders.Count(o => o.Customer == Customer);
            Status = $"Found {n} orders for {Customer}";
        });
        Catalog = Enumerable.Range(1, CatalogCount).Select(i => $"Part {i:D4}").ToList();
    }

    public ICommand SaveCommand { get; }
    public ICommand PublishCommand { get; }
    public ICommand MenuCommand { get; }
    public ICommand TileCommand { get; }
    public ICommand FindCommand { get; }

    public string Text { get => _text; set => Set(ref _text, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public bool CanPublish { get => _canPublish; set => Set(ref _canPublish, value); }
    public bool WordWrap { get => _wordWrap; set => Set(ref _wordWrap, value); }

    public IReadOnlyList<string> Fruits { get; } = ["Apple", "Banana", "Cherry"];
    public string? Fruit { get => _fruit; set { if (Set(ref _fruit, value)) Status = "Fruit: " + value; } }
    public IReadOnlyList<string> Sizes { get; } = ["Small", "Medium", "Large"];
    public string Size { get => _size; set { if (Set(ref _size, value)) Status = "Size: " + value; } }
    public double Volume { get => _volume; set { if (Set(ref _volume, value)) Status = $"Volume: {value:0}"; } }

    public string Customer { get => _customer; set => Set(ref _customer, value); }
    public string OrdersStatus { get => _ordersStatus; set => Set(ref _ordersStatus, value); }
    public ObservableCollection<Order> Orders { get => _orders; private set => Set(ref _orders, value); }
    public IReadOnlyList<string> Catalog { get; }

    /// Publish turns on after 800 ms; orders arrive after a second, built off the UI thread.
    public async Task StartAsync()
    {
        var publish = Task.Delay(800).ContinueWith(_ => CanPublish = true, TaskScheduler.FromCurrentSynchronizationContext());
        await Task.Delay(1000);
        var orders = await Task.Run(() => Enumerable.Range(1, OrderCount)
            .Select(i => new Order(i, Customers[(i - 1) % Customers.Length], 10m + i % 997, i % 3 == 0 ? "Shipped" : "Open"))
            .ToList());
        Orders = new ObservableCollection<Order>(orders);
        OrdersStatus = $"{OrderCount} orders loaded";
        await publish;
    }
}

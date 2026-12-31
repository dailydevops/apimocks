namespace Shop.Mock;

using NetEvolve.Understudy.Runtime;
using Shop.Mock.Orders;

/// <summary>The order 4711 is missing. Selected with the header or <c>Mock__Scenario</c>.</summary>
[MockScenario("order-not-found")]
public sealed class OrderNotFound : IOrdersScenario
{
    public void Configure(OrdersScenarioBuilder mock) =>
        mock.GetOrder.When(r => r.Id == "4711").Respond404(new Problem { Title = "Order not found" });
}

namespace MockProject;

using MockProject.Orders;
using NetEvolve.Understudy.Runtime;

/// <summary>The order 4711 is missing. Selected with the header <c>X-Mock-Scenario</c> or <c>Mock__Scenario</c>.</summary>
[MockScenario("order-not-found")]
public sealed class OrderNotFound : IOrdersScenario
{
    public void Configure(OrdersScenarioBuilder mock) =>
        mock.GetOrder.When(r => r.Id == "4711").Respond404(new Problem { Title = "Order not found" });
}

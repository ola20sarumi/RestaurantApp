using backend.Models;

namespace backend.AI;

// The only form in which an order may be shown to a model (for example as the result of an "order status" tool).
// Privacy rule (docs/ai-threat-model.md, rule 4): no customer name, phone, email or delivery address. The order
// reference is left out too: it works like a password for /order/{reference}, and the model has no use for it.
// Never pass an Order entity or OrderTracking (which has the customer's name) to a model; build one of these.
public record AiOrderView(
    string Status,
    string FulfillmentType,
    DateTime OrderDate,
    decimal TotalAmount,
    string PaymentMethod,
    string PaymentStatus,
    IReadOnlyList<AiOrderViewItem> Items)
{
    // `order.Items` must be loaded with their products.
    public static AiOrderView From(Order order) => new(
        order.Status,
        order.FulfillmentType,
        order.OrderDate,
        order.TotalAmount,
        order.PaymentMethod,
        order.PaymentStatus,
        order.Items.Select(i => new AiOrderViewItem(i.Product.Name, i.Quantity, i.UnitPrice)).ToList());
}

public record AiOrderViewItem(string Name, int Quantity, decimal UnitPrice);

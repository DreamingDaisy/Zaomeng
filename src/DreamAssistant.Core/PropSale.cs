namespace DreamAssistant.Core;

public sealed record PropSale(GameInventoryItem Item,GameInventoryReadback Before)
{
    public decimal Expected=>(decimal)(Item.SalePrice??0)*Item.Quantity;
    public bool Available=>!Before.SaleProtected && Before.Souls is >=0 && Item.SaleKey!=null &&
        Item.ValidPropSale("items") && Item.Quantity>0 && Before.Items is {} bag &&
        bag.Rows.Count(r=>r.ItemId==Item.ItemId)==1 && bag.Rows.Any(r=>ReferenceEquals(Item,r)) &&
        bag.Rows.Count(r=>r.SaleKey==Item.SaleKey || r.ActionKey==Item.SaleKey || r.SecondActionKey==Item.SaleKey)==1;
    public bool Confirmed(GameInventoryActionResult result)=>Available && result.Status=="completed" &&
        result.Inventory is {Items:{} bag,Souls:long balance} after && after.Save==Before.Save &&
        after.ObservedAt>Before.ObservedAt && bag.Rows.All(r=>r.ItemId!=Item.ItemId) &&
        balance-Before.Souls==Expected;
}

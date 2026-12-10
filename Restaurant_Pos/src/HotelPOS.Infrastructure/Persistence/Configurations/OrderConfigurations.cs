using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Domain.Identity;
using HotelPOS.Domain.Menu;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HotelPOS.Infrastructure.Persistence.Configurations;

internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public const string NumberSequence = "OrderNumbers";

    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("Orders", t =>
        {
            t.HasCheckConstraint("CK_Orders_OrderType", ConfigurationHelpers.EnumCheck<OrderType>("OrderType"));
            t.HasCheckConstraint("CK_Orders_Status", ConfigurationHelpers.EnumCheck<OrderStatus>("Status"));
            t.HasCheckConstraint("CK_Orders_GuestCount", "\"GuestCount\" > 0");
        });
        builder.Property(o => o.OrderNumber).HasDefaultValueSql($"nextval('\"{NumberSequence}\"')");
        builder.HasIndex(o => o.OrderNumber).IsUnique();
        // One order per creating request key (null for orders made before the key was stored).
        builder.HasIndex(o => o.IdempotencyKey).IsUnique().HasFilter("\"IdempotencyKey\" IS NOT NULL");
        builder.Property(o => o.OrderType).HasDefaultValue(OrderType.DineIn);
        builder.Property(o => o.Notes).HasMaxLength(OrderLimits.NotesMaxLength);
        builder.Property(o => o.CustomerName).HasMaxLength(OrderLimits.CustomerNameMaxLength);
        builder.Property(o => o.CustomerPhone).HasMaxLength(OrderLimits.CustomerPhoneMaxLength);
        builder.Property(o => o.DeliveryAddress).HasMaxLength(OrderLimits.DeliveryAddressMaxLength);
        builder.Property(o => o.DeliveryNotes).HasMaxLength(OrderLimits.NotesMaxLength);
        builder.Property(o => o.CancelReason).HasMaxLength(OrderLimits.ReasonMaxLength);
        builder.Property(o => o.RowVersion).IsRowVersion();
        builder.HasOne<Order>().WithMany().HasForeignKey(o => o.ConsolidatedIntoOrderId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(o => o.ConsolidatedIntoOrderId).HasFilter("\"ConsolidatedIntoOrderId\" IS NOT NULL");
        builder.HasOne<Order>().WithMany().HasForeignKey(o => o.ParentOrderId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(o => o.ParentOrderId).HasFilter("\"ParentOrderId\" IS NOT NULL");

        var inactive = string.Join(", ", new[] { OrderStatus.Paid, OrderStatus.Completed, OrderStatus.Cancelled }.Select(s => (int)s));
        builder.HasIndex(o => o.TableId).IsUnique(false).HasFilter($"\"TableId\" IS NOT NULL AND \"Status\" NOT IN ({inactive})").HasDatabaseName("IX_Orders_TableId_Active");
        builder.Property(o => o.BillLetter).HasMaxLength(2);
        builder.HasIndex(o => new { o.TableId, o.BillLetter })
            .IsUnique()
            .HasFilter($"\"TableId\" IS NOT NULL AND \"BillLetter\" IS NOT NULL AND \"Status\" NOT IN ({inactive})")
            .HasDatabaseName("IX_Orders_TableId_BillLetter_Active");
        builder.HasIndex(o => o.Status);
        builder.HasIndex(o => o.OrderType);
        builder.HasIndex(o => new { o.WaiterId, o.CreatedAt });

        builder.Property(o => o.LockedByWaiterName).HasMaxLength(100);
        builder.Property(o => o.TableId).IsRequired(false);
        builder.HasOne(o => o.Table).WithMany().HasForeignKey(o => o.TableId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.WaiterId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(o => o.Items).WithOne().HasForeignKey(i => i.OrderId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(o => o.OrderChairs).WithOne(oc => oc.Order).HasForeignKey(oc => oc.OrderId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(o => o.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(o => o.OrderChairs).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(o => o.ActiveItems);
        builder.Ignore(o => o.ApproxSubtotal);
        builder.Ignore(o => o.CurrentBatch);
    }
}

internal sealed class OrderItemConfiguration : IEntityTypeConfiguration<OrderItem>
{
    public void Configure(EntityTypeBuilder<OrderItem> builder)
    {
        builder.ToTable("OrderItems", t =>
        {
            t.HasCheckConstraint("CK_OrderItems_Status", ConfigurationHelpers.EnumCheck<OrderItemStatus>("Status"));
            t.HasCheckConstraint("CK_OrderItems_Quantity", "\"Quantity\" > 0");
        });
        builder.Property(i => i.ItemName).HasMaxLength(MenuLimits.NameMaxLength).IsRequired();
        builder.Property(i => i.Notes).HasMaxLength(OrderLimits.NotesMaxLength);
        builder.Property(i => i.CancelReason).HasMaxLength(OrderLimits.ReasonMaxLength);
        builder.Property(i => i.TaxRatePercent).HasPrecision(5, 2);
        builder.Property(i => i.PortionName).HasMaxLength(MenuLimits.PortionNameMaxLength);
        builder.Property(i => i.PortionUnit).HasMaxLength(10);
        builder.Property(i => i.PortionQuantity).HasPrecision(18, 3);
        builder.Property(i => i.SeatCode).HasMaxLength(16);
        builder.Property(i => i.ChairId).IsRequired(false);
        builder.Property(i => i.ServingChairIdsCsv).HasColumnName("ServingChairIds").HasMaxLength(HotelPOS.Domain.Orders.OrderItem.ServingChairIdsMaxLength);
        builder.Property(i => i.ServingChairsLabel).HasMaxLength(HotelPOS.Domain.Orders.OrderItem.ServingChairsLabelMaxLength);
        builder.Ignore(i => i.ServingChairIds);
        builder.Property(i => i.ServingTableCode).HasMaxLength(HotelPOS.Contracts.Floor.FloorLimits.CodeMaxLength);
        builder.Property(i => i.IsShareLine).HasDefaultValue(false);
        builder.HasOne<HotelPOS.Domain.Floor.Table>().WithMany().HasForeignKey(i => i.ServingTableId).IsRequired(false).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(i => i.ServingTableId);
        builder.HasIndex(i => i.ChairId);
        builder.HasIndex(i => i.OrderId);
        // Deleting a portion keeps the order line: the name, quantity, unit and price are frozen on it.
        builder.HasOne<MenuItemPortion>().WithMany().HasForeignKey(i => i.PortionId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<HotelPOS.Domain.Floor.Chair>().WithMany().HasForeignKey(i => i.ChairId).OnDelete(DeleteBehavior.SetNull);
        builder.Ignore(i => i.DisplayName);
        builder.HasOne<MenuItem>().WithMany().HasForeignKey(i => i.MenuItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(i => i.Modifiers).WithOne().HasForeignKey(m => m.OrderItemId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(i => i.Modifiers).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(i => i.LineTotal);
    }
}

internal sealed class OrderItemModifierConfiguration : IEntityTypeConfiguration<OrderItemModifier>
{
    public void Configure(EntityTypeBuilder<OrderItemModifier> builder)
    {
        builder.ToTable("OrderItemModifiers");
        builder.Property(m => m.Name).HasMaxLength(MenuLimits.NameMaxLength).IsRequired();
        builder.HasOne<ModifierOption>().WithMany().HasForeignKey(m => m.ModifierOptionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OrderChairConfiguration : IEntityTypeConfiguration<OrderChair>
{
    public void Configure(EntityTypeBuilder<OrderChair> builder)
    {
        builder.ToTable("OrderChairs", t => t.HasCheckConstraint("CK_OrderChairs_ReleaseReason", "\"ReleaseReason\" IS NULL OR \"ReleaseReason\" IN (1, 2, 3, 4, 5, 6, 7)"));
        builder.HasIndex(oc => oc.OrderId);
        // HPOS-F007: Enforce at PostgreSQL level that a chair belongs to at most one open/active order at a time.
        builder.HasIndex(oc => oc.ChairId).IsUnique().HasFilter("\"IsActive\" = TRUE").HasDatabaseName("IX_OrderChairs_ChairId_Active");
        builder.HasOne(oc => oc.Chair)
            .WithMany()
            .HasForeignKey(oc => oc.ChairId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OrderBatchKeyConfiguration : IEntityTypeConfiguration<OrderBatchKey>
{
    public void Configure(EntityTypeBuilder<OrderBatchKey> builder)
    {
        builder.ToTable("OrderBatchKeys");
        // The key is the primary key: two requests with the same key can never both commit a batch.
        builder.HasKey(k => k.IdempotencyKey);
        builder.Property(k => k.IdempotencyKey).ValueGeneratedNever();
        builder.HasIndex(k => k.OrderId);
        builder.HasOne<Order>().WithMany().HasForeignKey(k => k.OrderId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class OrderConsolidationConfiguration : IEntityTypeConfiguration<OrderConsolidation>
{
    public void Configure(EntityTypeBuilder<OrderConsolidation> builder)
    {
        builder.ToTable("OrderConsolidations");
        builder.Property(c => c.Reason).HasMaxLength(OrderLimits.ReasonMaxLength).IsRequired();
        builder.HasOne<Order>().WithMany().HasForeignKey(c => c.SourceOrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Order>().WithMany().HasForeignKey(c => c.TargetOrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(c => c.SourceOrderId);
        builder.HasIndex(c => c.TargetOrderId);
    }
}

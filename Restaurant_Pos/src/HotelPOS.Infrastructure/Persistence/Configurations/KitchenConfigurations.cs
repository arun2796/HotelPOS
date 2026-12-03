using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Menu;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HotelPOS.Infrastructure.Persistence.Configurations;

internal sealed class KitchenOrderConfiguration : IEntityTypeConfiguration<KitchenOrder>
{
    public void Configure(EntityTypeBuilder<KitchenOrder> builder)
    {
        builder.ToTable("KitchenOrders", t =>
        {
            t.HasCheckConstraint("CK_KitchenOrders_Status", ConfigurationHelpers.EnumCheck<KitchenOrderStatus>("Status"));
            // Null until the ticket is Completed (and for rows completed before the backfill); append-only enum values.
            t.HasCheckConstraint("CK_KitchenOrders_PickupKind", "\"PickupKind\" IS NULL OR " + ConfigurationHelpers.EnumCheck<PickupKind>("PickupKind"));
        });
        builder.Property(k => k.TicketNumber).HasMaxLength(40).IsRequired();
        builder.Property(k => k.SeatCode).HasMaxLength(16);
        builder.Property(k => k.TableLabelAtCreate).HasMaxLength(60);
        builder.Property(k => k.ChairsLabelAtCreate).HasMaxLength(120);
        builder.Property(k => k.WaiterNameAtCreate).HasMaxLength(120);
        builder.Property(k => k.LastRecallReason).HasMaxLength(300);
        builder.Property(k => k.CollectedBy).HasMaxLength(120);
        builder.HasIndex(k => k.TicketNumber).IsUnique();
        builder.HasIndex(k => k.OrderId);
        builder.HasIndex(k => new { k.PreparationStationId, k.Status });
        // PF3: the kitchen board without a station filter reads the open tickets by status, oldest first; the station index above needs a station.
        builder.HasIndex(k => new { k.Status, k.CreatedAt }).HasDatabaseName("IX_KitchenOrders_Status_CreatedAt");
        builder.Property(k => k.RowVersion).IsRowVersion();
        builder.HasOne(k => k.Order).WithMany().HasForeignKey(k => k.OrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PreparationStation>().WithMany().HasForeignKey(k => k.PreparationStationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(k => k.Items).WithOne(i => i.KitchenOrder).HasForeignKey(i => i.KitchenOrderId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(k => k.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(k => k.IsOpen);
    }
}

internal sealed class KitchenOrderItemConfiguration : IEntityTypeConfiguration<KitchenOrderItem>
{
    public void Configure(EntityTypeBuilder<KitchenOrderItem> builder)
    {
        builder.ToTable("KitchenOrderItems", t => t.HasCheckConstraint("CK_KitchenOrderItems_Quantity", "\"Quantity\" > 0"));
        builder.HasIndex(i => i.OrderItemId);
        builder.HasOne(i => i.OrderItem).WithMany().HasForeignKey(i => i.OrderItemId).OnDelete(DeleteBehavior.Restrict);
    }
}

// Phase 8 (ORD-006, KIT-006): the CANCEL / AMEND slips of a ticket and the lines on them.
internal sealed class KitchenVoidTicketConfiguration : IEntityTypeConfiguration<KitchenVoidTicket>
{
    public void Configure(EntityTypeBuilder<KitchenVoidTicket> builder)
    {
        builder.ToTable("KitchenVoidTickets");
        builder.Property(v => v.SlipNumber).HasMaxLength(50).IsRequired();
        builder.HasIndex(v => v.SlipNumber).IsUnique();
        builder.HasIndex(v => v.KitchenOrderId);
        builder.HasIndex(v => new { v.PreparationStationId, v.CreatedAt });
        builder.HasOne(v => v.KitchenOrder).WithMany().HasForeignKey(v => v.KitchenOrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PreparationStation>().WithMany().HasForeignKey(v => v.PreparationStationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(v => v.Amendments).WithOne(a => a.KitchenVoidTicket).HasForeignKey(a => a.KitchenVoidTicketId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(v => v.Amendments).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class KitchenOrderAmendmentConfiguration : IEntityTypeConfiguration<KitchenOrderAmendment>
{
    public void Configure(EntityTypeBuilder<KitchenOrderAmendment> builder)
    {
        builder.ToTable("KitchenOrderAmendments", t => t.HasCheckConstraint("CK_KitchenOrderAmendments_Kind", ConfigurationHelpers.EnumCheck<AmendKind>("Kind")));
        builder.Property(a => a.ItemName).HasMaxLength(200).IsRequired();
        builder.Property(a => a.OldNote).HasMaxLength(500);
        builder.Property(a => a.NewNote).HasMaxLength(500);
        builder.Property(a => a.Reason).HasMaxLength(300);
        builder.HasIndex(a => a.KitchenOrderId);
        builder.HasIndex(a => a.OrderItemId);
    }
}

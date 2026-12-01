# Domain logic audit

Reviewed `Order`, `OrderItem`, `Bill`, table-seat, menu-portion and stock domain paths. Prices, modifiers, taxes and portions are snapshot onto order/bill lines; order lifecycle rejects invalid transitions; billing holds split parts open until every part settles. Seat codes are parsed/normalized server-side and validated against merged-table capacities through `OrderItemFactory`.

No separate confirmed domain-calculation defect was found in reviewed paths. Required runtime verification remains: exact GST scenarios, percentage/rounding edge cases, partial/full refund after day close, and simultaneous seat-group operations.

# Teaching Mode

Enable computer use and set `LocalInteraction__TeachingEnabled=true`. Use a Manager or Admin account.

```mermaid
flowchart LR
    R[Record trusted events] --> E[Review, reorder, remove, set waits]
    E --> T[Test with a PDF, save disabled]
    T --> V[Save as new version]
    V --> P[Replay through the harness, with review and approval]
```

1. In Agent Control Center select **Record order form actions**.
2. Choose the customer, then product and quantity. Use **Add item** for another line. Select **Stop recording**.
3. Name the workflow. Review the selector and parameter of each step, remove or move steps and set optional waits.
4. Select **Use this recording for a test**, return to Agent Control Center, load a synthetic PDF with the same line count and run the test. Saving an order is not offered during a test.
5. Select **Save tested workflow**. Later, pick it under **Use taught workflow**. **Review and edit** loads it again; a tested edit is stored as the next version.

## Stored definition

Each step holds `action` (`type_text` or `click_element`), `control`, `selector`, `parameter`, `waitMs` and `verify`. The workflow holds `name`, `version`, `window` (`/orders/new`), `precondition` (`empty_order_form`) and `onError` (`stop_and_ask_user`). The schema rejects any other property or selector. Typed values, credentials, tokens, PDF content and screen images are never recorded. Coordinates are not used.

| Requested parameter | Handling |
| --- | --- |
| `customer_code` | Customer selection, resolved from the document by exact ERP name (the ERP has no customer code) |
| `product_code` | Product selection, resolved by exact name (the product master has no SKU) |
| `quantity` | Quantity input |
| `unit_price` | Not typed. The ERP sets the price; the agent verifies and reports differences |
| `delivery_date` | Not supported: the sales order screen has no such field |

## Limits

Up to ten workflows per user are kept in the current browser (`localStorage`). They are not shared between machines, and only the latest version of a name is retained. Only the sales order screen can be taught. The Visual Workflow Designer runs backend read and approval nodes and cannot drive a screen, so it is not reused here.

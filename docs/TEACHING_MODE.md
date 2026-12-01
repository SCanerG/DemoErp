# Teaching Mode

Enable browser computer use and set `LocalInteraction__TeachingEnabled=true` in the Windows API environment. Use an authorized Manager or Admin account.

1. In Agent Control Center, select **Record order form actions**. The standard order form opens.
2. Select the customer, then select a product and enter a quantity. Use the standard **Add item** control for another line. Finish by selecting **Stop recording**.
3. Name the workflow and review the steps. Remove duplicate or accidental steps and select **Use this recording for a test**.
4. Return to Agent Control Center, load a synthetic PDF with the same line count and test the recorded procedure.
5. Review the populated form and select **Save tested workflow**. A later document can use the saved workflow through **Use taught workflow**.

Recording listens for trusted events on the declared order controls. Each step has a fixed parameter slot. At replay, the customer, product and quantity values come from the reviewed PDF and current ERP matches. The versioned workflow contains the name and allowed steps only. It is stored per DemoERP user in the current browser. Credentials, field values, photos, PDF bytes and tokens are excluded. Teaching and test replay withhold the save action. This version teaches the sales order form and keeps one validated workflow per user and browser. The existing Workflow Designer continues to handle backend workflows.

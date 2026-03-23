# TASK-013: Create Blazor Settings UI page

## Status: COMPLETE

## Changes
Created a full-featured Settings page at `/settings` with two tabbed sections.

### Section 1: Proxy API Configuration
- Table displaying all DB-stored proxy configs (Name, BaseUrl, Status, Timeout, Description)
- Add/Edit form with Name, BaseUrl, Description, Timeout, Enabled fields
- Delete button per row
- Saves via ProxyRegistry.AddOrUpdate() which persists to SQLite and refreshes cache
- URL validation on Base URL field
- Name field disabled during edit mode

### Section 2: App Settings
- Table showing all AppSettings grouped by Category
- Category filter dropdown
- Add/Edit form with Key, Value, Category, Description fields
- Delete button per row
- Saves via SettingsService.SetAsync() (upsert to SQLite)
- Key field disabled during edit mode

### UI Features
- Tab navigation between Proxy APIs and App Settings
- Success/error messages via tg-alert divs
- Uses existing CSS classes (tg-card, tg-btn, form-input, form-label, status-badge, etc.)
- Matches visual style of ProxyConfig.razor
- InteractiveServer render mode

## Files Created
- `src/ToolGateway.Host/Components/Pages/Settings.razor`

## Verification
- Settings.razor exists at Components/Pages/Settings.razor
- Page routable at /settings
- Proxy API section shows all DB-stored configs with CRUD
- App Settings section shows all key-value settings grouped by category with CRUD
- Visual style matches existing pages

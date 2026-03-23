# TASK-014: Update NavMenu.razor — add Settings link

## Status: COMPLETE

## Changes
Added a Settings navigation link to NavMenu.razor, placed after "Setup" and before "Logs":

```html
<div class="nav-item px-3">
    <NavLink class="nav-link" href="settings">
        <span class="bi bi-settings-nav-menu" aria-hidden="true"></span> Settings
    </NavLink>
</div>
```

## Files Modified
- `src/ToolGateway.Host/Components/Layout/NavMenu.razor` — added Settings nav item

## Verification
- NavMenu.razor has a Settings link pointing to href="settings"
- Settings link appears between Setup and Logs in the navigation
- All existing nav items preserved (Dashboard, Plugins, Tests, API Proxy, API Tester, Proxy Logs, Setup, Logs, Help)

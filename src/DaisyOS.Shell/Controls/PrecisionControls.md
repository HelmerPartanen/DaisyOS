# DaisyOS precision controls

These shared controls use DaisyOS semantic theme brushes and icons, with native text and slider input behavior. Examples are included in the UIKit app.

```xml
<c:DaisyAdjustmentSlider Label="Exposure" DisplayScale="2" Unit="EV"
                        Value="{Binding Exposure}" EditCompleted="OnAdjustmentCommitted" />
<c:DaisyNumberField Value="1920" Minimum="1" Maximum="30000"
                   FormatString="0" Unit="px" AutomationProperties.Name="Width" />
<c:DaisySegmentedControl Labels="Adjust|Crop|Resize" SelectedIndex="0" />
```

`DaisyAdjustmentSlider` derives from Slider. Its range defaults to −1…1, with SmallChange 0.01. DisplayScale changes only the displayed number and number-entry conversion (2 gives −2…+2 EV; 100 gives −100…+100). ValueChanged supplies continuous previews; EditCompleted ends a pointer gesture, keyboard adjustment, numeric commit, or reset. Treat the gesture as one undo operation. The neutral range rail fills from zero, in both directions. Exact entry, per-adjustment reset, pointer dragging and native keyboard navigation share one value.

`DaisyNumberField` exposes decimal? Value, decimal Minimum/Maximum/Increment, FormatString, Unit, ShowSteppers and IsCompact. Valid drafts commit on Enter, blur, or Commit(). Invalid drafts leave Value unchanged and display a validation border; Escape/Revert() restores the committed value. Current-culture and invariant decimal separators are accepted without ambiguous thousands separators. FormatString="0" rounds integer entry. The mouse wheel never alters a numeric value. FocusInput() selects the field; ValueChanged reports committed values, Committed reports completion. Step buttons and Up/Down honor the increment and range.

`DaisySegmentedControl` uses pipe-separated labels, SelectedIndex and SelectionChanged. Exactly one segment is checked; clicking the selected segment keeps it selected. Left/Right and Home/End navigate. Selection changes immediately rather than leaving multiple segments highlighted during a fade.

`DaisyFloatingMaterial` hosts a compact floating control at an explicit Width/Height. Set MaterialContent to the control to display. With DaisyOS's actual Wayland backend, it uses an anchored, non-grabbing native popup surface, allowing KWin to blur the application's content behind it. Its 16px transparent shadow gutter and 14px corner radius match the native popup blur-mask contract. It restores an opaque in-window card on inactive/non-Wayland windows, closes with hidden/minimized owners, and releases native surfaces on detach. Native material controls have a separate input root; forward application-level shortcuts to the owner as Photos does.

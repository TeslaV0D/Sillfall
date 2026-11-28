# Covered monitors – manual checklist

ADR-0016, amendment “covered monitors”. On real hardware, ideally with two monitors (one in portrait). Weather on
(snow or rain plus a visitor), snow lying on the taskbar before each step.

## One monitor

- [ ] Maximize a window: no flakes above it, no snow on the taskbar of that monitor.
- [ ] Restore it: the weather comes back, the snow on the taskbar is still there.
- [ ] Two windows snapped left and right (Win+Left, Win+Right): no weather. Move one a little away from the edge: the
      weather comes back.
- [ ] Four windows in a grid (snap layouts): no weather.
- [ ] Windows that overlap but leave a visible gap: weather stays.
- [ ] Browser video full screen (F11 or the video's full-screen button): no weather.
- [ ] With every monitor covered: the CPU/GPU load of Sillfall in Task Manager drops to about zero (render loop off).

## Two monitors

- [ ] Maximize a window on monitor 1: monitor 2 keeps its weather, monitor 1 has none (also not on its taskbar).
- [ ] Full-screen video on monitor 2: monitor 1 keeps its weather.
- [ ] Game in exclusive full screen: the weather pauses everywhere (as before).
- [ ] Presentation mode: the weather pauses everywhere (as before).

## Visitors

- [ ] A visitor on a monitor that gets covered cannot be clicked there (no invisible hit window), and clicks go to
      the maximized window.

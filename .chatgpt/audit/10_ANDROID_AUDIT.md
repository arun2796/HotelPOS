# Android audit

Android targets `net10.0-android`, minimum supported API 26, and shares client UI. It built during the suite, but with obsolete MAUI root-page, nullable-dereference and Android API availability warnings. `BackgroundAlerts.cs:230` invokes the three-argument foreground-service call whose analyzer requires Android 34 while the project supports API 26.

Finding HPOS-004 is SUSPECTED pending device/emulator reproduction. APK install, notification permission, foreground/background state, LAN discovery, back navigation, rotation and release signing were not executed.

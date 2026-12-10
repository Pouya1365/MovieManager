# اصلاح خطاهای ساخت CoverGallery3D

- دو فراخوانی نامعتبر Thickness(10,5) در CoverGallery3D.cs به Thickness(10,5,10,5) تغییر یافتند.
- فضای نام، عمومی بودن کلاس، سازنده عمومی بدون پارامتر و ارجاعات پروژه‌های Movies و People به Settings بررسی شدند.
- خطاهای MC3074 احتمالاً پیامد خطای ساخت Settings هستند. پس از Clean Solution و Rebuild Solution مجدداً بررسی شوند.
- این اصلاح روی آخرین نسخه Appearance Studio 500 انجام شده است. هیچ قابلیت یا فایل دیگری حذف نشده است.
- کامپایل WPF در محیط حاضر انجام نشده است.

- یک فراخوانی مشابه در PersonCollaborationMapWindow.cs نیز از Thickness(16,8) به Thickness(16,8,16,8) اصلاح شد.

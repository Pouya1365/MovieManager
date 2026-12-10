using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Reflection;

namespace MovieManager.Localization;

/// <summary>Application-wide localization catalog backed by embedded JSON language packs.</summary>
public sealed class LocalizationService : INotifyPropertyChanged
{
    private static readonly IReadOnlyDictionary<string, (string En, string Fa, string De, string Es, string Fr, string Ar)> Catalog =
        new Dictionary<string, (string, string, string, string, string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Stop speech"] = ("Stop speech", "توقف گفتار", "Sprachausgabe stoppen", "Detener voz", "Arrêter la voix", "إيقاف الكلام"),
            ["Voice input is Persian and processed locally with Whisper. Speech output uses your configured local Persian Piper voice."] = ("Voice input is Persian and processed locally with Whisper. Speech output uses your configured local Persian Piper voice.", "ورودی صوتی فارسی با Whisper روی همین دستگاه پردازش می‌شود و پاسخ صوتی با صدای فارسی Piper پخش می‌شود.", "Persische Spracheingaben werden lokal mit Whisper verarbeitet. Die Sprachausgabe nutzt Ihre lokale persische Piper-Stimme.", "La voz persa se procesa localmente con Whisper y la respuesta se reproduce con tu voz persa de Piper.", "La voix persane est traitée localement avec Whisper et la réponse utilise votre voix Piper persane locale.", "تُعالج المدخلات الفارسية محلياً باستخدام Whisper، ويُشغّل الرد بصوت Piper فارسي محلي."),
            ["Theme preview active. Save settings to keep this choice."] = ("Theme preview active. Save settings to keep this choice.", "پیش‌نمایش تم فعال شد. برای نگه‌داشتن این انتخاب، تنظیمات را ذخیره کنید.", "Themenvorschau aktiv. Speichern Sie die Einstellungen, um diese Auswahl zu behalten.", "Vista previa del tema activa. Guarda los ajustes para conservar esta elección.", "Aperçu du thème actif. Enregistrez les paramètres pour conserver ce choix.", "معاينة السمة نشطة. احفظ الإعدادات للاحتفاظ بهذا الاختيار."),
            ["Theme preview could not be loaded: "] = ("Theme preview could not be loaded: ", "پیش‌نمایش تم بارگذاری نشد: ", "Themenvorschau konnte nicht geladen werden: ", "No se pudo cargar la vista previa del tema: ", "Impossible de charger l’aperçu du thème : ", "تعذر تحميل معاينة السمة: "),
            ["Check voice setup"] = ("Check voice setup", "بررسی تنظیمات دستیار صوتی", "Spracheinstellungen prüfen", "Comprobar configuración de voz", "Vérifier la configuration vocale", "التحقق من إعداد الصوت"),
            ["Not checked yet."] = ("Not checked yet.", "هنوز بررسی نشده است.", "Noch nicht geprüft.", "Aún no comprobado.", "Pas encore vérifié.", "لم يتم التحقق بعد."),
            ["Voice setup files found. Microphone and model execution still need a live test."] = ("Voice setup files found. Microphone and model execution still need a live test.", "فایل‌های لازم پیدا شدند؛ عملکرد میکروفن و اجرای مدل‌ها باید در تست واقعی بررسی شود.", "Sprachdateien gefunden. Mikrofon und Modellausführung müssen noch praktisch getestet werden.", "Se encontraron los archivos. El micrófono y los modelos aún requieren una prueba real.", "Fichiers vocaux trouvés. Le microphone et les modèles doivent encore être testés en conditions réelles.", "تم العثور على ملفات الصوت. لا يزال يلزم اختبار الميكروفون وتشغيل النماذج عملياً."),
            ["Voice setup needs attention: "] = ("Voice setup needs attention: ", "تنظیمات دستیار صوتی نیاز به بررسی دارد: ", "Sprachkonfiguration muss geprüft werden: ", "La configuración de voz requiere atención: ", "La configuration vocale nécessite une vérification : ", "إعداد الصوت يحتاج إلى مراجعة: "),
            ["Whisper CLI executable not found"] = ("Whisper CLI executable not found", "فایل اجرایی Whisper CLI پیدا نشد", "Whisper-CLI-Datei nicht gefunden", "No se encontró el ejecutable de Whisper CLI", "Exécutable Whisper CLI introuvable", "لم يتم العثور على ملف Whisper CLI"),
            ["Whisper model file not found"] = ("Whisper model file not found", "فایل مدل Whisper پیدا نشد", "Whisper-Modell nicht gefunden", "No se encontró el modelo Whisper", "Modèle Whisper introuvable", "لم يتم العثور على نموذج Whisper"),
            ["Piper executable not found"] = ("Piper executable not found", "فایل اجرایی Piper پیدا نشد", "Piper-Datei nicht gefunden", "No se encontró el ejecutable Piper", "Exécutable Piper introuvable", "لم يتم العثور على ملف Piper"),
            ["Persian Piper ONNX model not found"] = ("Persian Piper ONNX model not found", "مدل ONNX صدای فارسی Piper پیدا نشد", "Persisches Piper-ONNX-Modell nicht gefunden", "No se encontró el modelo ONNX persa de Piper", "Modèle ONNX persan Piper introuvable", "لم يتم العثور على نموذج Piper ONNX الفارسي"),
            ["Piper model configuration (.onnx.json) not found"] = ("Piper model configuration (.onnx.json) not found", "فایل تنظیمات مدل Piper با پسوند onnx.json پیدا نشد", "Piper-Modellkonfiguration (.onnx.json) nicht gefunden", "No se encontró la configuración del modelo Piper (.onnx.json)", "Configuration du modèle Piper (.onnx.json) introuvable", "لم يتم العثور على ملف إعداد نموذج Piper (.onnx.json)"),
            ["Recording Persian audio. Speak, then choose Stop & Send."] = ("Recording Persian audio. Speak, then choose Stop & Send.", "در حال ضبط صدای فارسی هستیم؛ صحبت کنید و سپس «توقف و ارسال» را بزنید.", "Persische Audioaufnahme läuft. Sprechen Sie und wählen Sie dann „Stoppen & senden“.", "Grabando audio persa. Habla y luego selecciona «Detener y enviar».", "Enregistrement audio persan. Parlez puis choisissez « Arrêter et envoyer ».", "يتم تسجيل الصوت الفارسي. تحدث ثم اختر «إيقاف وإرسال»."),
            ["Could not start recording: "] = ("Could not start recording: ", "شروع ضبط ممکن نشد: ", "Aufnahme konnte nicht gestartet werden: ", "No se pudo iniciar la grabación: ", "Impossible de démarrer l’enregistrement : ", "تعذر بدء التسجيل: "),
            ["Transcribing Persian speech locally..."] = ("Transcribing Persian speech locally...", "در حال تبدیل گفتار فارسی به متن روی دستگاه...", "Persische Sprache wird lokal transkribiert...", "Transcribiendo voz persa localmente...", "Transcription locale de la voix persane...", "يتم تحويل الكلام الفارسي إلى نص محلياً..."),
            ["Speech recognition failed: "] = ("Speech recognition failed: ", "تشخیص گفتار انجام نشد: ", "Spracherkennung fehlgeschlagen: ", "Falló el reconocimiento de voz: ", "Échec de la reconnaissance vocale : ", "فشل التعرف على الكلام: "),
            ["Persian voice assistant is disabled in Settings."] = ("Persian voice assistant is disabled in Settings.", "دستیار صوتی فارسی در تنظیمات غیرفعال است.", "Der persische Sprachassistent ist in den Einstellungen deaktiviert.", "El asistente de voz persa está desactivado en Ajustes.", "L’assistant vocal persan est désactivé dans les paramètres.", "المساعد الصوتي الفارسي معطل في الإعدادات."),
            ["Persian speech response played."] = ("Persian speech response played.", "پاسخ صوتی فارسی پخش شد.", "Persische Sprachausgabe wurde abgespielt.", "Se reprodujo la respuesta de voz persa.", "La réponse vocale persane a été lue.", "تم تشغيل الرد الصوتي الفارسي."),
            ["Could not play Persian speech: "] = ("Could not play Persian speech: ", "پخش صدای فارسی ممکن نشد: ", "Persische Sprachausgabe konnte nicht abgespielt werden: ", "No se pudo reproducir la voz persa: ", "Impossible de lire la voix persane : ", "تعذّر تشغيل الكلام الفارسي: "),
            ["Persian speech stopped."] = ("Persian speech stopped.", "پخش گفتار فارسی متوقف شد.", "Persische Sprachausgabe gestoppt.", "Se detuvo la voz persa.", "Lecture vocale persane arrêtée.", "تم إيقاف الكلام الفارسي."),
            ["Stopping Persian speech..."] = ("Stopping Persian speech...", "در حال توقف گفتار فارسی...", "Persische Sprachausgabe wird gestoppt...", "Deteniendo la voz persa...", "Arrêt de la voix persane...", "جارٍ إيقاف الكلام الفارسي..."),
            ["Text response is ready, but Persian speech is not configured: "] = ("Text response is ready, but Persian speech is not configured: ", "پاسخ متنی آماده است، اما صدای فارسی تنظیم نشده است: ", "Die Textantwort ist bereit, aber die persische Sprachausgabe ist nicht konfiguriert: ", "La respuesta de texto está lista, pero la voz persa no está configurada: ", "La réponse texte est prête, mais la voix persane n’est pas configurée : ", "الرد النصي جاهز، لكن الصوت الفارسي غير مهيأ: "),
            ["Select the multilingual Whisper model in Settings first."] = ("Select the multilingual Whisper model in Settings first.", "ابتدا مدل چندزبانه Whisper را در تنظیمات انتخاب کنید.", "Wählen Sie zuerst das mehrsprachige Whisper-Modell in den Einstellungen aus.", "Selecciona primero el modelo multilingüe de Whisper en Ajustes.", "Sélectionnez d’abord le modèle Whisper multilingue dans les paramètres.", "اختر أولاً نموذج Whisper متعدد اللغات من الإعدادات."),
            ["Selected theme:"] = ("Selected theme:", "تم انتخاب‌شده:", "Ausgewähltes Design:", "Tema seleccionado:", "Thème sélectionné :", "السمة المحددة:"),
            ["Cinema Noir · Gold (Premium)"] = ("Cinema Noir · Gold (Premium)", "سینما نوآر · طلایی (ویژه)", "Cinema Noir · Gold (Premium)", "Cinema Noir · Dorado (Premium)", "Cinema Noir · Or (Premium)", "سينما نوار · ذهبي (مميز)"),
            ["Midnight Blue · Premium"] = ("Midnight Blue · Premium", "آبی نیمه‌شب · ویژه", "Mitternachtsblau · Premium", "Azul medianoche · Premium", "Bleu nuit · Premium", "أزرق منتصف الليل · مميز"),
            ["Velvet Red · Premium"] = ("Velvet Red · Premium", "قرمز مخملی · ویژه", "Samtrot · Premium", "Rojo terciopelo · Premium", "Rouge velours · Premium", "أحمر مخملي · مميز"),
            ["OLED Black · Premium"] = ("OLED Black · Premium", "مشکی OLED · ویژه", "OLED-Schwarz · Premium", "Negro OLED · Premium", "Noir OLED · Premium", "أسود OLED · مميز"),
            ["ULTIMATE CINEMA"] = ("ULTIMATE CINEMA", "سینمای نهایی", "ULTIMATE-KINO", "CINE DEFINITIVO", "CINÉMA ULTIME", "السينما المتكاملة"),
            ["YOUR PERSONAL CINEMA"] = ("YOUR PERSONAL CINEMA", "سینمای شخصی شما", "IHR PERSÖNLICHES KINO", "TU CINE PERSONAL", "VOTRE CINÉMA PERSONNEL", "سينماك الشخصي"),
            ["Discover · Curate · Enjoy"] = ("Discover · Curate · Enjoy", "کشف کنید · انتخاب کنید · لذت ببرید", "Entdecken · Kuratieren · Genießen", "Descubre · Selecciona · Disfruta", "Découvrir · Choisir · Profiter", "اكتشف · اختر · استمتع"),
            ["Your cinema companion"] = ("Your cinema companion", "همراه سینمایی شما", "Ihr Kinobegleiter", "Tu compañero de cine", "Votre compagnon cinéma", "رفيقك السينمائي"),
            ["Speak Persian"] = ("Speak Persian", "صحبت به فارسی", "Persisch sprechen", "Hablar en persa", "Parler persan", "تحدث بالفارسية"),
            ["Stop & Send"] = ("Stop & Send", "توقف و ارسال", "Stoppen & senden", "Detener y enviar", "Arrêter et envoyer", "إيقاف وإرسال"),
            ["Speak answer in Persian"] = ("Speak answer in Persian", "پاسخ را به فارسی بخوان", "Antwort auf Persisch vorlesen", "Leer respuesta en persa", "Lire la réponse en persan", "اقرأ الإجابة بالفارسية"),
            ["Ask your library. Discover your next favorite film."] = ("Ask your library. Discover your next favorite film.", "از آرشیوت بپرس و فیلم محبوب بعدی‌ات را پیدا کن.", "Fragen Sie Ihre Bibliothek und entdecken Sie Ihren nächsten Lieblingsfilm.", "Consulta tu biblioteca y descubre tu próxima película favorita.", "Interrogez votre bibliothèque et découvrez votre prochain film préféré.", "اسأل مكتبتك واكتشف فيلمك المفضل التالي."),
            ["Persian voice assistant / دستیار صوتی فارسی"] = ("Persian voice assistant", "دستیار صوتی فارسی", "Persischer Sprachassistent", "Asistente de voz persa", "Assistant vocal persan", "مساعد صوتي فارسي"),
            ["Voice input is processed locally with whisper.cpp (Persian language). Persian speech output uses a local Piper voice model. No audio is uploaded to a cloud service."] = ("Voice input is processed locally with whisper.cpp (Persian language). Persian speech output uses a local Piper voice model. No audio is uploaded to a cloud service.", "ورودی صوتی با whisper.cpp و به‌صورت محلی پردازش می‌شود. خروجی گفتار فارسی از مدل محلی Piper استفاده می‌کند و هیچ صدایی به فضای ابری ارسال نمی‌شود.", "Spracheingaben werden lokal mit whisper.cpp verarbeitet. Die persische Sprachausgabe nutzt ein lokales Piper-Modell. Es werden keine Audiodaten in eine Cloud hochgeladen.", "La voz se procesa localmente con whisper.cpp. La salida persa utiliza un modelo Piper local. No se envía audio a la nube.", "La voix est traitée localement avec whisper.cpp. La synthèse persane utilise un modèle Piper local. Aucun audio n’est envoyé au cloud.", "تُعالج المدخلات الصوتية محلياً باستخدام whisper.cpp، ويستخدم إخراج الكلام الفارسي نموذج Piper محلياً. لا يتم رفع الصوت إلى السحابة."),
            ["Enable Persian voice assistant / فعال‌سازی دستیار صوتی فارسی"] = ("Enable Persian voice assistant", "فعال‌سازی دستیار صوتی فارسی", "Persischen Sprachassistenten aktivieren", "Activar asistente de voz persa", "Activer l’assistant vocal persan", "تفعيل المساعد الصوتي الفارسي"),
            ["Whisper CLI executable"] = ("Whisper CLI executable", "فایل اجرایی Whisper CLI", "Whisper-CLI-Datei", "Ejecutable de Whisper CLI", "Exécutable Whisper CLI", "ملف Whisper CLI التنفيذي"),
            ["Whisper multilingual model (GGML .bin)"] = ("Whisper multilingual model (GGML .bin)", "مدل چندزبانه Whisper (فایل GGML با پسوند bin)", "Mehrsprachiges Whisper-Modell (GGML .bin)", "Modelo multilingüe Whisper (GGML .bin)", "Modèle Whisper multilingue (GGML .bin)", "نموذج Whisper متعدد اللغات (GGML .bin)"),
            ["Piper executable"] = ("Piper executable", "فایل اجرایی Piper", "Piper-Datei", "Ejecutable de Piper", "Exécutable Piper", "ملف Piper التنفيذي"),
            ["Persian Piper voice model (.onnx)"] = ("Persian Piper voice model (.onnx)", "مدل صدای فارسی Piper (فایل onnx)", "Persisches Piper-Stimmenmodell (.onnx)", "Modelo de voz persa Piper (.onnx)", "Modèle vocal persan Piper (.onnx)", "نموذج صوت Piper فارسي (.onnx)"),
            ["Install a Persian-compatible Whisper model and a Persian Piper .onnx voice model. The models are not bundled with MovieManager; choose files you have obtained and licensed."] = ("Install a Persian-compatible Whisper model and a Persian Piper .onnx voice model. The models are not bundled with MovieManager; choose files you have obtained and licensed.", "یک مدل Whisper سازگار با زبان فارسی و یک مدل صدای فارسی Piper با پسوند onnx تهیه کنید. این مدل‌ها همراه برنامه ارائه نمی‌شوند؛ فقط فایل‌هایی را انتخاب کنید که مجاز به استفاده از آن‌ها هستید.", "Installieren Sie ein persisch kompatibles Whisper-Modell und ein persisches Piper-ONNX-Stimmenmodell. Die Modelle sind nicht enthalten; wählen Sie rechtmäßig bezogene Dateien.", "Instala un modelo Whisper compatible con persa y una voz Piper persa ONNX. No se incluyen los modelos; selecciona archivos obtenidos legalmente.", "Installez un modèle Whisper compatible avec le persan et une voix Piper persane ONNX. Les modèles ne sont pas inclus ; choisissez des fichiers obtenus légalement.", "ثبّت نموذج Whisper متوافقاً مع الفارسية ونموذج صوت Piper فارسي بصيغة ONNX. لا تتضمن MovieManager هذه النماذج؛ اختر ملفات حصلت عليها وترخيصها يسمح باستخدامها."),
            ["Cinema Noir"] = ("Cinema Noir", "سینما نوآر", "Cinema Noir", "Cinema Noir", "Cinema Noir", "سينما نوار"),
            ["Gold · Premium"] = ("Gold · Premium", "طلایی · ویژه", "Gold · Premium", "Dorado · Premium", "Or · Premium", "ذهبي · مميز"),
            ["Midnight Blue"] = ("Midnight Blue", "آبی نیمه‌شب", "Mitternachtsblau", "Azul medianoche", "Bleu nuit", "أزرق منتصف الليل"),
            ["Velvet Red"] = ("Velvet Red", "قرمز مخملی", "Samtrot", "Rojo terciopelo", "Rouge velours", "أحمر مخملي"),
            ["OLED Black"] = ("OLED Black", "مشکی OLED", "OLED-Schwarz", "Negro OLED", "Noir OLED", "أسود OLED"),
            ["Premium"] = ("Premium", "ویژه", "Premium", "Premium", "Premium", "مميز"),
            ["Theme selected. Save settings to apply it."] = ("Theme selected. Save settings to apply it.", "تم انتخاب شد. برای اعمال، تنظیمات را ذخیره کنید.", "Design ausgewählt. Speichern Sie die Einstellungen, um es anzuwenden.", "Tema seleccionado. Guarda los ajustes para aplicarlo.", "Thème sélectionné. Enregistrez les paramètres pour l’appliquer.", "تم اختيار السمة. احفظ الإعدادات لتطبيقها."),
            ["Premium Cinema Themes"] = ("Premium Cinema Themes", "تم‌های ویژه سینمایی", "Premium-Kinodesigns", "Temas Cinema Premium", "Thèmes Cinema Premium", "سمات سينمائية مميزة"),
            ["Select a theme card, then save settings to apply it."] = ("Select a theme card, then save settings to apply it.", "یک کارت تم را انتخاب کنید و برای اعمال آن تنظیمات را ذخیره کنید.", "Wählen Sie eine Designkarte und speichern Sie die Einstellungen, um sie anzuwenden.", "Selecciona una tarjeta de tema y guarda los ajustes para aplicarlo.", "Choisissez une carte de thème puis enregistrez les paramètres pour l’appliquer.", "اختر بطاقة سمة ثم احفظ الإعدادات لتطبيقها."),
            ["Cinema AI Copilot"] = ("Cinema AI Copilot", "دستیار هوشمند سینما", "Cinema-KI-Assistent", "Copiloto de IA cinematográfica", "Assistant IA cinéma", "مساعد ذكاء السينما"),
            ["Cinema Copilot"] = ("Cinema Copilot", "دستیار سینما", "Cinema-Assistent", "Asistente de cine", "Assistant cinéma", "مساعد السينما"),
            ["Open Night Planner"] = ("Open Night Planner", "باز کردن برنامه‌ریز تماشا", "Filmabend-Planer öffnen", "Abrir planificador de noche", "Ouvrir le planificateur de soirée", "فتح مخطط الأمسية"),
            ["Explore Movie Universe"] = ("Explore Movie Universe", "کاوش جهان سینما", "Film-Universum erkunden", "Explorar universo cinematográfico", "Explorer l’univers du cinéma", "استكشف عالم السينما"),
            ["Search a Scene"] = ("Search a Scene", "جستجوی یک صحنه", "Eine Szene suchen", "Buscar una escena", "Rechercher une scène", "ابحث عن مشهد"),
            ["Cinema Intelligence"] = ("Cinema Intelligence", "هوشمندی سینما", "Cinema-Intelligenz", "Inteligencia cinematográfica", "Intelligence cinéma", "ذكاء السينما"),
            ["Open Archive Studio"] = ("Open Archive Studio", "باز کردن استودیوی آرشیو", "Archivstudio öffnen", "Abrir estudio de archivo", "Ouvrir le studio d’archives", "فتح استوديو الأرشيف"),
            ["Open Operations Center"] = ("Open Operations Center", "باز کردن مرکز عملیات", "Betriebszentrale öffnen", "Abrir centro de operaciones", "Ouvrir le centre des opérations", "فتح مركز العمليات"),
            ["Open Cinema Ecosystem"] = ("Open Cinema Ecosystem", "باز کردن اکوسیستم سینما", "Kino-Ökosystem öffnen", "Abrir ecosistema de cine", "Ouvrir l’écosystème cinéma", "فتح منظومة السينما"),
            ["Ask a question to begin."] = ("Ask a question to begin.", "برای شروع پرسش خود را بنویسید یا با صدای فارسی بگویید.", "Stellen Sie eine Frage, um zu beginnen.", "Haz una pregunta para comenzar.", "Posez une question pour commencer.", "اطرح سؤالاً للبدء."),
            ["Suggested matches"] = ("Suggested matches", "پیشنهادهای مرتبط", "Passende Vorschläge", "Coincidencias sugeridas", "Suggestions pertinentes", "مطابقات مقترحة"),
            ["Ask"] = ("Ask", "بپرس", "Fragen", "Preguntar", "Demander", "اسأل"),
            ["CINEMA AI · PERSONAL MOVIE GUIDE"] = ("CINEMA AI · PERSONAL MOVIE GUIDE", "هوش سینمایی · راهنمای شخصی فیلم", "CINEMA-KI · PERSÖNLICHER FILMGUIDE", "IA DE CINE · GUÍA PERSONAL", "IA CINÉMA · GUIDE PERSONNEL", "ذكاء السينما · دليل الأفلام الشخصي"),
            ["ASSISTANT RESPONSE"] = ("ASSISTANT RESPONSE", "پاسخ دستیار", "ANTWORT DES ASSISTENTEN", "RESPUESTA DEL ASISTENTE", "RÉPONSE DE L’ASSISTANT", "رد المساعد"),
            ["DISCOVERY"] = ("DISCOVERY", "کشف فیلم", "ENTDECKEN", "DESCUBRIMIENTO", "DÉCOUVERTE", "الاكتشاف"),
            ["PERSIAN VOICE"] = ("PERSIAN VOICE", "دستیار صوتی فارسی", "PERSISCHE SPRACHE", "VOZ PERSA", "VOIX PERSE", "الصوت الفارسي"),
            ["LOCAL AI"] = ("LOCAL AI", "هوش مصنوعی محلی", "LOKALE KI", "IA LOCAL", "IA LOCALE", "ذكاء اصطناعي محلي"),
            ["AppTitle"] = ("Movie Manager", "مدیریت فیلم", "Filmverwaltung", "Gestor de películas", "Gestionnaire de films", "مدير الأفلام"),
            ["Dashboard"] = ("Dashboard", "داشبورد", "Übersicht", "Panel", "Tableau de bord", "لوحة التحكم"),
            ["Movies"] = ("Movies", "فیلم‌ها", "Filme", "Películas", "Films", "الأفلام"),
            ["Series"] = ("TV Series", "سریال‌ها", "Serien", "Series", "Séries", "المسلسلات"),
            ["People"] = ("People", "بازیگران و عوامل", "Personen", "Personas", "Personnes", "الأشخاص"),
            ["AddMovie"] = ("Add movie", "افزودن فیلم", "Film hinzufügen", "Añadir película", "Ajouter un film", "إضافة فيلم"),
            ["Search"] = ("Search movies…", "جستجوی فیلم‌ها…", "Filme suchen…", "Buscar películas…", "Rechercher des films…", "ابحث عن الأفلام…"),
            ["OriginalTitle"] = ("Original title", "عنوان اصلی", "Originaltitel", "Título original", "Titre original", "العنوان الأصلي"),
            ["PersianTitle"] = ("Persian title", "عنوان فارسی", "Persischer Titel", "Título persa", "Titre persan", "العنوان الفارسي"),
            ["Year"] = ("Year", "سال", "Jahr", "Año", "Année", "السنة"),
            ["Save"] = ("Save", "ذخیره", "Speichern", "Guardar", "Enregistrer", "حفظ"),
            ["Cancel"] = ("Cancel", "انصراف", "Abbrechen", "Cancelar", "Annuler", "إلغاء"),
            ["NoMovies"] = ("No movies yet", "هنوز فیلمی ثبت نشده است", "Noch keine Filme", "Aún no hay películas", "Aucun film pour le moment", "لا توجد أفلام بعد"),
            ["ArtworkGallery"] = ("Artwork Gallery", "گالری تصاویر", "Bildergalerie", "Galería de imágenes", "Galerie d’images", "معرض الصور"),
            ["GallerySubtitle"] = ("Manage posters, backdrops and personal artwork", "مدیریت پوسترها، تصاویر پس‌زمینه و تصاویر شخصی فیلم", "Poster, Hintergründe und eigene Bilder verwalten", "Gestiona pósteres, fondos e imágenes", "Gérez affiches, arrière-plans et images", "إدارة الملصقات والخلفيات والصور"),
            ["DownloadTmdb"] = ("Download from TMDB", "دریافت از TMDB", "Von TMDB laden", "Descargar de TMDB", "Télécharger depuis TMDB", "تنزيل من TMDB"),
            ["AddLocal"] = ("Add local images", "افزودن تصاویر محلی", "Lokale Bilder hinzufügen", "Añadir imágenes locales", "Ajouter des images locales", "إضافة صور محلية"),
            ["ImportProfiles"] = ("Import cast profiles", "دریافت تصاویر عوامل", "Porträts der Besetzung importieren", "Importar perfiles del reparto", "Importer les portraits", "استيراد صور طاقم العمل"),
            ["SelectedImage"] = ("Selected image", "تصویر انتخاب‌شده", "Ausgewähltes Bild", "Imagen seleccionada", "Image sélectionnée", "الصورة المحددة"),
            ["SetPrimary"] = ("Set as primary", "انتخاب به‌عنوان تصویر اصلی", "Als Hauptbild festlegen", "Establecer como principal", "Définir comme principale", "تعيين كصورة رئيسية"),
            ["CompareImages"] = ("Compare selected images", "مقایسه تصاویر انتخاب‌شده", "Ausgewählte Bilder vergleichen", "Comparar imágenes", "Comparer les images", "مقارنة الصور المحددة"),
            ["DeleteGallery"] = ("Delete from gallery", "حذف از گالری", "Aus Galerie löschen", "Eliminar de la galería", "Supprimer de la galerie", "حذف من المعرض"),
            ["Close"] = ("Close", "بستن", "Schließen", "Cerrar", "Fermer", "إغلاق"),
            ["All"] = ("All", "همه", "Alle", "Todo", "Tout", "الكل"),
            ["SearchGallery"] = ("Search gallery", "جستجو در گالری", "Galerie durchsuchen", "Buscar en galería", "Rechercher dans la galerie", "البحث في المعرض"),
            ["ClearFilters"] = ("Clear filters", "پاک کردن فیلترها", "Filter löschen", "Limpiar filtros", "Effacer les filtres", "مسح عوامل التصفية"),
            ["Language"] = ("Language", "زبان", "Sprache", "Idioma", "Langue", "اللغة"),
            ["Theme"] = ("Theme", "تم", "Design", "Tema", "Thème", "السمة"),
            ["Workspace"] = ("WORKSPACE", "محیط کار", "ARBEITSBEREICH", "ESPACIO DE TRABAJO", "ESPACE DE TRAVAIL", "مساحة العمل"),
            ["CinemaHub"] = ("Cinema Intelligence Hub", "مرکز هوشمندی سینما", "Cinema-Intelligenzzentrale", "Centro de inteligencia cinematográfica", "Centre d’intelligence cinéma", "مركز ذكاء السينما"),
            ["Profiles"] = ("Profiles", "پروفایل‌ها", "Profile", "Perfiles", "Profils", "الملفات الشخصية"),
            ["Discover"] = ("Discover", "کشف فیلم", "Entdecken", "Descubrir", "Découvrir", "اكتشف"),
            ["CinemaDna"] = ("Cinema DNA & Universe", "DNA و جهان سینما", "Cinema-DNA & Universum", "ADN y universo del cine", "ADN et univers du cinéma", "حمض السينما والكون"),
            ["CinemaExplorer"] = ("Cinema Universe Explorer", "کاوشگر جهان سینما", "Cinema-Universum-Explorer", "Explorador del universo cinematográfico", "Explorateur de l’univers cinéma", "مستكشف عالم السينما"),
            ["ArchiveStudio"] = ("Cinema Archive Studio", "استودیوی آرشیو سینما", "Kinoarchiv-Studio", "Estudio de archivo cinematográfico", "Studio d’archives cinéma", "استوديو أرشيف السينما"),
            ["PersonalArchive"] = ("Personal Archive & Planner", "آرشیو و برنامه‌ریز شخصی", "Persönliches Archiv & Planung", "Archivo y planificador personal", "Archives et planificateur personnel", "الأرشيف والمخطط الشخصي"),
            ["Acquisition"] = ("Acquisition & Archive Operations", "عملیات تهیه و آرشیو", "Beschaffung & Archivbetrieb", "Adquisición y operaciones de archivo", "Acquisition et opérations d’archives", "عمليات الاقتناء والأرشفة"),
            ["Security"] = ("Security & Audit Center", "مرکز امنیت و ممیزی", "Sicherheits- und Auditcenter", "Centro de seguridad y auditoría", "Centre de sécurité et d’audit", "مركز الأمان والتدقيق"),
            ["Ecosystem"] = ("Cinema Ecosystem Command Center", "مرکز فرماندهی اکوسیستم سینما", "Steuerzentrale des Kino-Ökosystems", "Centro de control del ecosistema cinematográfico", "Centre de commande de l’écosystème cinéma", "مركز قيادة منظومة السينما"),
            ["SemanticSearch"] = ("Cinema DNA Search", "جستجوی DNA سینما", "Cinema-DNA-Suche", "Búsqueda ADN del cine", "Recherche ADN cinéma", "بحث حمض السينما"),
            ["AdvancedSearch"] = ("Advanced Search", "جستجوی پیشرفته", "Erweiterte Suche", "Búsqueda avanzada", "Recherche avancée", "بحث متقدم"),
            ["MovieLibrary"] = ("Movie Library", "کتابخانه فیلم", "Filmbibliothek", "Biblioteca de películas", "Bibliothèque de films", "مكتبة الأفلام"),
            ["PeopleNav"] = ("People", "افراد", "Personen", "Personas", "Personnes", "الأشخاص"),
            ["PosterMedia"] = ("Poster & Media", "پوستر و رسانه", "Poster & Medien", "Póster y medios", "Affiches et médias", "الملصقات والوسائط"),
            ["MultiDrive"] = ("Multi-Drive Intelligence", "هوشمندی چنددرایوی", "Multi-Drive-Intelligenz", "Inteligencia multidisco", "Intelligence multi-disques", "ذكاء الأقراص المتعددة"),
            ["MissingMedia"] = ("Smart Missing Media", "رسانه‌های گمشده هوشمند", "Intelligente fehlende Medien", "Medios faltantes inteligentes", "Médias manquants intelligents", "الوسائط المفقودة الذكية"),
            ["MediaQuality"] = ("Media Quality Comparator", "مقایسه کیفیت رسانه", "Medienqualitätsvergleich", "Comparador de calidad multimedia", "Comparateur de qualité média", "مقارنة جودة الوسائط"),
            ["MetadataEngine"] = ("Metadata Engine", "موتور فراداده", "Metadaten-Engine", "Motor de metadatos", "Moteur de métadonnées", "محرك البيانات الوصفية"),
            ["ImdbTop"] = ("IMDb Top 250", "۲۵۰ فیلم برتر IMDb", "IMDb Top 250", "IMDb Top 250", "IMDb Top 250", "أفضل 250 فيلماً على IMDb"),
            ["MetadataReview"] = ("Metadata Review", "بازبینی فراداده", "Metadatenprüfung", "Revisión de metadatos", "Vérification des métadonnées", "مراجعة البيانات الوصفية"),
            ["FileScanner"] = ("File Scanner", "اسکنر فایل", "Datei-Scanner", "Escáner de archivos", "Scanner de fichiers", "فاحص الملفات"),
            ["LibraryManager"] = ("Library Manager", "مدیریت کتابخانه", "Bibliotheksverwaltung", "Gestor de biblioteca", "Gestionnaire de bibliothèque", "مدير المكتبة"),
            ["SubtitleManager"] = ("Subtitle Manager", "مدیریت زیرنویس", "Untertitelverwaltung", "Gestor de subtítulos", "Gestionnaire de sous-titres", "مدير الترجمات"),
            ["SubtitleAutomation"] = ("Subtitle Automation & Audit", "اتوماسیون و بررسی زیرنویس", "Untertitel-Automatisierung & Prüfung", "Automatización y auditoría de subtítulos", "Automatisation et audit des sous-titres", "أتمتة وتدقيق الترجمات"),
            ["TvSeries"] = ("TV Series", "سریال‌ها", "Serien", "Series", "Séries", "المسلسلات"),
            ["SeriesSchedule"] = ("Series Airing Schedule", "برنامه پخش سریال‌ها", "Serien-Ausstrahlungsplan", "Calendario de emisión", "Calendrier de diffusion", "جدول عرض المسلسلات"),
            ["Collections"] = ("Collections", "مجموعه‌ها", "Sammlungen", "Colecciones", "Collections", "المجموعات"),
            ["WatchScheduler"] = ("Watch Scheduler", "برنامه‌ریز تماشا", "Wiedergabeplaner", "Planificador de visionado", "Planificateur de visionnage", "مجدول المشاهدة"),
            ["Statistics"] = ("Statistics", "آمار", "Statistiken", "Estadísticas", "Statistiques", "الإحصائيات"),
            ["Settings"] = ("Settings", "تنظیمات", "Einstellungen", "Configuración", "Paramètres", "الإعدادات"),
            ["CatalogSubtitle"] = ("Your personal movie collection, beautifully organized", "مجموعه شخصی فیلم‌های شما، مرتب و تماشایی", "Ihre persönliche Filmsammlung – stilvoll organisiert", "Tu colección personal de películas, organizada", "Votre collection de films personnelle et bien organisée", "مجموعتك الشخصية من الأفلام، منظمة بأناقة"),
            ["Posters"] = ("Posters", "پوسترها", "Poster", "Pósteres", "Affiches", "الملصقات"),
            ["List"] = ("List", "فهرست", "Liste", "Lista", "Liste", "قائمة"),
            ["YourCollection"] = ("Your collection", "مجموعه شما", "Ihre Sammlung", "Tu colección", "Votre collection", "مجموعتك"),
            ["SelectPosterHint"] = ("Select a poster to see details or start playback", "برای دیدن جزئیات یا پخش، یک پوستر انتخاب کنید", "Wählen Sie ein Poster für Details oder Wiedergabe", "Selecciona un póster para ver detalles o reproducir", "Sélectionnez une affiche pour voir les détails ou lire", "اختر ملصقاً لعرض التفاصيل أو التشغيل"),
            ["Play"] = ("Play", "پخش", "Abspielen", "Reproducir", "Lire", "تشغيل"),
            ["Details"] = ("Details", "جزئیات", "Details", "Detalles", "Détails", "التفاصيل"),
            ["MarkWatched"] = ("Watched", "تماشا شد", "Gesehen", "Vista", "Vu", "تمت المشاهدة"),
            ["Edit"] = ("Edit", "ویرایش", "Bearbeiten", "Editar", "Modifier", "تعديل"),
            ["Title"] = ("Title", "عنوان", "Titel", "Título", "Titre", "العنوان"),
            ["WatchStatus"] = ("Watch status", "وضعیت تماشا", "Wiedergabestatus", "Estado", "Statut", "حالة المشاهدة"),
            ["PersonalRating"] = ("Personal rating", "امتیاز شخصی", "Persönliche Bewertung", "Valoración personal", "Note personnelle", "التقييم الشخصي"),
            ["MovieSingular"] = ("movie", "فیلم", "Film", "película", "film", "فيلم"),
            ["MoviePlural"] = ("movies", "فیلم", "Filme", "películas", "films", "أفلام"),
            ["EmptyLibraryDescription"] = ("Add a movie to start building your personal cinema collection.", "برای ساخت کتابخانه سینمایی خود، اولین فیلم را اضافه کنید.", "Fügen Sie einen Film hinzu, um Ihre Sammlung aufzubauen.", "Añade una película para empezar tu colección.", "Ajoutez un film pour commencer votre collection.", "أضف فيلماً لبدء إنشاء مكتبتك السينمائية."),
            ["SelectMovieFirst"] = ("Select a movie first.", "ابتدا یک فیلم انتخاب کنید.", "Bitte wählen Sie zuerst einen Film.", "Primero selecciona una película.", "Sélectionnez d’abord un film.", "يرجى اختيار فيلم أولاً."),
            ["SmartPlayback"] = ("Smart playback", "پخش هوشمند", "Intelligente Wiedergabe", "Reproducción inteligente", "Lecture intelligente", "التشغيل الذكي"),
            ["MovieDetails"] = ("Movie details", "جزئیات فیلم", "Filmdetails", "Detalles de la película", "Détails du film", "تفاصيل الفيلم"),
            ["FindTrailer"] = ("Find trailer", "جستجوی تریلر", "Trailer suchen", "Buscar tráiler", "Rechercher la bande-annonce", "البحث عن الإعلان"),
            ["OpenImdb"] = ("Open IMDb", "مشاهده در IMDb", "Auf IMDb öffnen", "Abrir IMDb", "Ouvrir IMDb", "فتح IMDb"),
            ["OpenTmdb"] = ("Open TMDB", "مشاهده در TMDB", "Auf TMDB öffnen", "Abrir TMDB", "Ouvrir TMDB", "فتح TMDB"),
            ["Overview"] = ("Overview", "خلاصه داستان", "Handlung", "Sinopsis", "Synopsis", "القصة"),
            ["PersonalNotes"] = ("Personal notes", "یادداشت شخصی", "Persönliche Notizen", "Notas personales", "Notes personnelles", "ملاحظات شخصية"),
            ["AvailableVersions"] = ("Available versions", "نسخه‌های موجود", "Verfügbare Versionen", "Versiones disponibles", "Versions disponibles", "الإصدارات المتاحة"),
            ["LocalMediaFiles"] = ("Local media files", "فایل‌های رسانه‌ای محلی", "Lokale Mediendateien", "Archivos multimedia locales", "Fichiers multimédias locaux", "ملفات الوسائط المحلية"),
            ["Subtitles"] = ("Subtitles", "زیرنویس‌ها", "Untertitel", "Subtítulos", "Sous-titres", "الترجمات"),
            ["AudioTracks"] = ("Audio tracks & dubbing", "صدا و دوبله", "Audiospuren & Synchronisation", "Pistas de audio y doblaje", "Pistes audio et doublage", "المسارات الصوتية والدبلجة"),
            ["Ratings"] = ("Ratings", "امتیازها", "Bewertungen", "Puntuaciones", "Notes", "التقييمات"),
            ["MovieInformation"] = ("Movie information", "مشخصات فیلم", "Filminformationen", "Información de la película", "Informations du film", "معلومات الفيلم"),
            ["CastCrew"] = ("Cast & crew", "بازیگران و عوامل", "Besetzung & Crew", "Reparto y equipo", "Distribution et équipe", "طاقم التمثيل والعمل"),
            ["PosterVariant"] = ("Poster variant", "نسخه پوستر", "Poster-Variante", "Variante del póster", "Variante d’affiche", "نسخة الملصق"),
            ["UsePoster"] = ("Use poster", "استفاده از پوستر", "Poster verwenden", "Usar póster", "Utiliser l’affiche", "استخدام الملصق"),
            ["ManageGallery"] = ("Manage gallery", "مدیریت گالری", "Galerie verwalten", "Gestionar galería", "Gérer la galerie", "إدارة المعرض"),
            ["Awards"] = ("Awards", "جوایز", "Auszeichnungen", "Premios", "Récompenses", "الجوائز"),
            ["EditMovie"] = ("Edit movie", "ویرایش فیلم", "Film bearbeiten", "Editar película", "Modifier le film", "تعديل الفيلم"),
            ["OpenLinkError"] = ("Could not open link", "باز کردن پیوند ممکن نشد", "Link konnte nicht geöffnet werden", "No se pudo abrir el enlace", "Impossible d’ouvrir le lien", "تعذر فتح الرابط"),
            ["CinemaExperience"] = ("Cinema experience", "تجربه سینمایی", "Kinoerlebnis", "Experiencia cinematográfica", "Expérience cinéma", "تجربة سينمائية"),
            ["ArtworkGalleryHint"] = ("Artwork gallery · select an image to preview", "گالری تصاویر · برای پیش‌نمایش یک تصویر انتخاب کنید", "Bildergalerie · Bild zur Vorschau auswählen", "Galería · selecciona una imagen para previsualizar", "Galerie · sélectionnez une image à prévisualiser", "معرض الصور · اختر صورة للمعاينة"),
            ["TrailerPlayer"] = ("Trailer player", "پخش‌کننده تریلر", "Trailer-Player", "Reproductor de tráiler", "Lecteur de bande-annonce", "مشغل الإعلان"),
            ["TrailerPlayerHelp"] = ("Paste a direct MP4 / WMV trailer URL or local video path to play it here. YouTube links open in your browser.", "پیوند مستقیم ویدئوی MP4 / WMV یا مسیر فایل محلی را وارد کنید. پیوندهای YouTube در مرورگر باز می‌شوند.", "Fügen Sie eine direkte MP4-/WMV-URL oder einen lokalen Videopfad ein. YouTube-Links öffnen im Browser.", "Pega una URL directa MP4/WMV o una ruta de vídeo local. Los enlaces de YouTube se abren en el navegador.", "Collez une URL vidéo MP4/WMV directe ou un chemin local. Les liens YouTube s’ouvrent dans le navigateur.", "الصق رابط فيديو MP4/WMV مباشراً أو مسار ملف محلي. تفتح روابط YouTube في المتصفح."),
            ["PlayTrailer"] = ("Play trailer", "پخش تریلر", "Trailer abspielen", "Reproducir tráiler", "Lire la bande-annonce", "تشغيل الإعلان"),
            ["MoreLikeThis"] = ("More like this", "فیلم‌های مشابه", "Ähnliche Filme", "Más como esto", "Films similaires", "أفلام مشابهة"),
            ["EnterTrailerSource"] = ("Enter a trailer URL or local video path.", "پیوند تریلر یا مسیر فایل ویدئویی را وارد کنید.", "Geben Sie eine Trailer-URL oder einen lokalen Videopfad ein.", "Introduce una URL de tráiler o una ruta de vídeo local.", "Saisissez une URL de bande-annonce ou un chemin vidéo local.", "أدخل رابط الإعلان أو مسار ملف فيديو محلياً."),
            ["TrailerPlaybackError"] = ("Trailer playback error", "خطا در پخش تریلر", "Fehler bei der Trailerwiedergabe", "Error al reproducir el tráiler", "Erreur de lecture de la bande-annonce", "خطأ في تشغيل الإعلان"),
            ["Close / بستن"] = ("Close", "بستن", "Schließen", "Cerrar", "Fermer", "إغلاق"),
            ["Add"] = ("Add", "افزودن", "Hinzufügen", "Añadir", "Ajouter", "إضافة"),
            ["Delete"] = ("Delete", "حذف", "Löschen", "Eliminar", "Supprimer", "حذف"),
            ["Remove"] = ("Remove", "برداشتن", "Entfernen", "Quitar", "Retirer", "إزالة"),
            ["Refresh"] = ("Refresh", "تازه‌سازی", "Aktualisieren", "Actualizar", "Actualiser", "تحديث"),
            ["Browse"] = ("Browse", "مرور", "Durchsuchen", "Examinar", "Parcourir", "استعراض"),
            ["Browse…"] = ("Browse…", "انتخاب…", "Durchsuchen…", "Examinar…", "Parcourir…", "استعراض…"),
            ["Status"] = ("Status", "وضعیت", "Status", "Estado", "Statut", "الحالة"),
            ["Type"] = ("Type", "نوع", "Typ", "Tipo", "Type", "النوع"),
            ["Size"] = ("Size", "اندازه", "Größe", "Tamaño", "Taille", "الحجم"),
            ["Path"] = ("Path", "مسیر", "Pfad", "Ruta", "Chemin", "المسار"),
            ["File"] = ("File", "فایل", "Datei", "Archivo", "Fichier", "ملف"),
            ["Category"] = ("Category", "دسته‌بندی", "Kategorie", "Categoría", "Catégorie", "الفئة"),
            ["Any"] = ("Any", "هرکدام", "Beliebig", "Cualquiera", "N’importe lequel", "أيّ"),
            ["Missing"] = ("Missing", "گمشده", "Fehlt", "Faltante", "Manquant", "مفقود"),
            ["Ready"] = ("Ready", "آماده", "Bereit", "Listo", "Prêt", "جاهز"),
            ["Healthy"] = ("Healthy", "سالم", "Intakt", "Correcto", "Sain", "سليم"),
            ["Warning"] = ("Warning", "هشدار", "Warnung", "Advertencia", "Avertissement", "تحذير"),
            ["Error"] = ("Error", "خطا", "Fehler", "Error", "Erreur", "خطأ"),
            ["Clear"] = ("Clear", "پاک کردن", "Leeren", "Limpiar", "Effacer", "مسح"),
            ["Apply"] = ("Apply", "اعمال", "Anwenden", "Aplicar", "Appliquer", "تطبيق"),
            ["Export"] = ("Export", "خروجی", "Exportieren", "Exportar", "Exporter", "تصدير"),
            ["Import"] = ("Import", "درون‌ریزی", "Importieren", "Importar", "Importer", "استيراد"),
            ["Movie"] = ("Movie", "فیلم", "Film", "Película", "Film", "فيلم"),
            ["Episode"] = ("Episode", "قسمت", "Episode", "Episodio", "Épisode", "حلقة"),
            ["Season"] = ("Season", "فصل", "Staffel", "Temporada", "Saison", "موسم"),
            ["Name"] = ("Name", "نام", "Name", "Nombre", "Nom", "الاسم"),
            ["Director"] = ("Director", "کارگردان", "Regisseur", "Director", "Réalisateur", "المخرج"),
            ["Actor"] = ("Actor", "بازیگر", "Schauspieler", "Actor", "Acteur", "ممثل"),
            ["Genre"] = ("Genre", "ژانر", "Genre", "Género", "Genre", "النوع الفني"),
            ["Rating"] = ("Rating", "امتیاز", "Bewertung", "Calificación", "Note", "التقييم"),
            ["Score"] = ("Score", "امتیاز", "Punktzahl", "Puntuación", "Score", "النتيجة"),
            ["Duration"] = ("Duration", "مدت", "Dauer", "Duración", "Durée", "المدة"),
            ["Resolution"] = ("Resolution", "وضوح تصویر", "Auflösung", "Resolución", "Résolution", "الدقة"),
            ["Quality"] = ("Quality", "کیفیت", "Qualität", "Calidad", "Qualité", "الجودة"),
            ["Source"] = ("Source", "منبع", "Quelle", "Fuente", "Source", "المصدر"),
            ["Notes"] = ("Notes", "یادداشت‌ها", "Notizen", "Notas", "Notes", "ملاحظات"),
            ["Profile"] = ("Profile", "پروفایل", "Profil", "Perfil", "Profil", "الملف الشخصي"),
            ["Poster"] = ("Poster", "پوستر", "Poster", "Póster", "Affiche", "ملصق"),
            ["Backdrop"] = ("Backdrop", "تصویر پس‌زمینه", "Hintergrundbild", "Fondo", "Arrière-plan", "خلفية"),
            ["Watched"] = ("Watched", "تماشا شده", "Angesehen", "Visto", "Vu", "تمت مشاهدته"),
            ["Watching"] = ("Watching", "در حال تماشا", "Wird angesehen", "Viendo", "En cours", "قيد المشاهدة"),
            ["PlanToWatch"] = ("Plan to watch", "برای تماشا", "Zum Ansehen", "Pendiente", "À voir", "مخطط للمشاهدة"),
            ["ForDownloading"]=("ّForDownloading","برای دانلود","","","",""),
            ["Favorites"] = ("Favorites", "علاقه‌مندی‌ها", "Favoriten", "Favoritos", "Favoris", "المفضلة"),
            ["Playback"] = ("Playback", "پخش", "Wiedergabe", "Reproducción", "Lecture", "التشغيل"),
            ["Audio"] = ("Audio", "صدا", "Audio", "Audio", "Audio", "الصوت"),
            ["Enabled"] = ("Enabled", "فعال", "Aktiviert", "Habilitado", "Activé", "مفعّل"),
            ["Disabled"] = ("Disabled", "غیرفعال", "Deaktiviert", "Deshabilitado", "Désactivé", "معطّل"),
            ["High"] = ("High", "زیاد", "Hoch", "Alto", "Élevé", "مرتفع"),
            ["Medium"] = ("Medium", "متوسط", "Mittel", "Medio", "Moyen", "متوسط"),
            ["Low"] = ("Low", "کم", "Niedrig", "Bajo", "Faible", "منخفض"),
            ["Default"] = ("Default", "پیش‌فرض", "Standard", "Predeterminado", "Par défaut", "افتراضي"),
            ["Previous"] = ("Previous", "قبلی", "Zurück", "Anterior", "Précédent", "السابق"),
            ["Next"] = ("Next", "بعدی", "Weiter", "Siguiente", "Suivant", "التالي"),
            ["Pause"] = ("Pause", "مکث", "Pause", "Pausa", "Pause", "إيقاف مؤقت"),
            ["Stop"] = ("Stop", "توقف", "Stopp", "Detener", "Arrêter", "إيقاف"),
            ["Browse… / انتخاب فایل"] = ("Browse…", "انتخاب فایل…", "Durchsuchen…", "Examinar…", "Parcourir…", "استعراض…"),
            ["Language / زبان"] = ("Language", "زبان", "Sprache", "Idioma", "Langue", "اللغة"),
            ["Theme / تم"] = ("Theme", "تم", "Design", "Tema", "Thème", "السمة"),
            ["Movies / فیلم‌ها"] = ("Movies", "فیلم‌ها", "Filme", "Películas", "Films", "الأفلام"),
            ["Series / Type"] = ("Series / Type", "سریال / نوع", "Serien / Typ", "Series / Tipo", "Séries / Type", "المسلسلات / النوع"),
            ["Feel-good"] = ("Feel-good", "حال خوب", "Wohlfühl", "Optimista", "Réconfortant", "مبهج"),
            ["Mind-bending"] = ("Mind-bending", "ذهنی و پیچیده", "Mindbiegend", "Rompecabezas", "Casse-tête", "محير للعقل"),
            ["Suspense"] = ("Suspense", "تعلیق", "Spannung", "Suspense", "Suspense", "تشويق"),
            ["Action"] = ("Action", "اکشن", "Action", "Acción", "Action", "أكشن"),
            ["Romance"] = ("Romance", "عاشقانه", "Romanze", "Romance", "Romance", "رومانسي"),
            ["Sci-Fi"] = ("Sci-Fi", "علمی‌تخیلی", "Science-Fiction", "Ciencia ficción", "Science-fiction", "خيال علمي"),
            ["Drama"] = ("Drama", "درام", "Drama", "Drama", "Drame", "دراما"),
            ["Horror"] = ("Horror", "ترسناک", "Horror", "Terror", "Horreur", "رعب"),
            ["Any mood"] = ("Any mood", "هر حال‌وهوا", "Jede Stimmung", "Cualquier estado de ánimo", "Toutes les ambiances", "أي مزاج"),
            ["Settings & Customization"] = ("Settings & Customization", "تنظیمات و شخصی‌سازی", "Einstellungen & Anpassung", "Ajustes y personalización", "Paramètres et personnalisation", "الإعدادات والتخصيص"),
            ["Profile settings"] = ("Profile settings", "تنظیمات پروفایل", "Profileinstellungen", "Ajustes del perfil", "Paramètres du profil", "إعدادات الملف الشخصي"),
            ["Refresh recommendations"] = ("Refresh recommendations", "بروزرسانی پیشنهادها", "Empfehlungen aktualisieren", "Actualizar recomendaciones", "Actualiser les recommandations", "تحديث التوصيات"),
            ["Export CSV"] = ("Export CSV", "خروجی CSV", "CSV exportieren", "Exportar CSV", "Exporter CSV", "تصدير CSV"),
            ["Mark watched"] = ("Mark watched", "علامت‌گذاری به‌عنوان تماشا‌شده", "Als gesehen markieren", "Marcar como visto", "Marquer comme vu", "وضع علامة تمت المشاهدة"),
            ["Mark unwatched"] = ("Mark unwatched", "علامت‌گذاری به‌عنوان تماشا‌نشده", "Als ungesehen markieren", "Marcar como no visto", "Marquer comme non vu", "وضع علامة لم تتم المشاهدة"),
            ["Not interested"] = ("Not interested", "علاقه‌ای ندارم", "Nicht interessiert", "No me interesa", "Pas intéressé", "غير مهتم"),
            ["Watch status"] = ("Watch status", "وضعیت تماشا", "Sehstatus", "Estado de visionado", "État du visionnage", "حالة المشاهدة"),
            ["File path"] = ("File path", "مسیر فایل", "Dateipfad", "Ruta del archivo", "Chemin du fichier", "مسار الملف"),
            ["Registered files"] = ("Registered files", "فایل‌های ثبت‌شده", "Registrierte Dateien", "Archivos registrados", "Fichiers enregistrés", "الملفات المسجلة"),
            ["Potential savings"] = ("Potential savings", "صرفه‌جویی احتمالی", "Mögliches Einsparpotenzial", "Ahorro potencial", "Économies potentielles", "التوفير المحتمل"),
            ["No scan performed yet."] = ("No scan performed yet.", "هنوز اسکن انجام نشده است.", "Noch kein Scan durchgeführt.", "Aún no se ha realizado ningún análisis.", "Aucune analyse effectuée pour le moment.", "لم يتم إجراء فحص بعد."),
            ["No scan performed yet"] = ("No scan performed yet", "هنوز اسکن انجام نشده است", "Noch kein Scan durchgeführt", "Aún no se ha realizado ningún análisis", "Aucune analyse effectuée pour le moment", "لم يتم إجراء فحص بعد"),
            ["No profiles found."] = ("No profiles found.", "پروفایلی پیدا نشد.", "Keine Profile gefunden.", "No se encontraron perfiles.", "Aucun profil trouvé.", "لم يتم العثور على ملفات شخصية."),
            ["No profiles found"] = ("No profiles found", "پروفایلی پیدا نشد", "Keine Profile gefunden", "No se encontraron perfiles", "Aucun profil trouvé", "لم يتم العثور على ملفات شخصية"),
            ["Movie Library Health"] = ("Movie Library Health", "سلامت کتابخانه فیلم", "Status der Filmbibliothek", "Estado de la biblioteca de películas", "État de la vidéothèque", "سلامة مكتبة الأفلام"),
            ["Series Library Health"] = ("Series Library Health", "سلامت کتابخانه سریال", "Status der Serienbibliothek", "Estado de la biblioteca de series", "État de la bibliothèque de séries", "سلامة مكتبة المسلسلات"),
            ["Metadata Quality Center"] = ("Metadata Quality Center", "مرکز کیفیت فراداده", "Metadaten-Qualitätszentrum", "Centro de calidad de metadatos", "Centre de qualité des métadonnées", "مركز جودة البيانات الوصفية"),
            ["Cinema Operations Center"] = ("Cinema Operations Center", "مرکز عملیات سینما", "Cinema-Betriebszentrum", "Centro de operaciones de cine", "Centre des opérations cinéma", "مركز عمليات السينما"),
            ["Remote Control & Watch Party"] = ("Remote Control & Watch Party", "کنترل از راه دور و تماشای گروهی", "Fernbedienung & Watch-Party", "Control remoto y sesión compartida", "Télécommande et visionnage collectif", "التحكم عن بُعد والمشاهدة الجماعية"),
            ["Smart Missing Media"] = ("Smart Missing Media", "رسانه‌های گمشده هوشمند", "Intelligente fehlende Medien", "Medios ausentes inteligentes", "Médias manquants intelligents", "الوسائط المفقودة الذكية"),
            ["Professional Subtitle Editor"] = ("Professional Subtitle Editor", "ویرایشگر حرفه‌ای زیرنویس", "Professioneller Untertitel-Editor", "Editor profesional de subtítulos", "Éditeur professionnel de sous-titres", "محرر ترجمة احترافي"),
            ["Advanced Subtitle Manager"] = ("Advanced Subtitle Manager", "مدیریت پیشرفته زیرنویس", "Erweiterte Untertitelverwaltung", "Gestor avanzado de subtítulos", "Gestion avancée des sous-titres", "مدير الترجمات المتقدم"),
            ["Library"] = ("Library", "کتابخانه", "Bibliothek", "Biblioteca", "Bibliothèque", "المكتبة"),
            ["Health"] = ("Health", "سلامت", "Gesundheit", "Estado", "État", "الصحة"),
            ["Scan"] = ("Scan", "اسکن", "Scannen", "Escanear", "Analyser", "فحص"),
            ["Verify"] = ("Verify", "بررسی", "Überprüfen", "Verificar", "Vérifier", "تحقق"),
            ["Problems"] = ("Problems", "مشکلات", "Probleme", "Problemas", "Problèmes", "المشكلات"),
            ["Disk"] = ("Disk", "دیسک", "Datenträger", "Disco", "Disque", "القرص"),
            ["Usage"] = ("Usage", "مصرف", "Nutzung", "Uso", "Utilisation", "الاستخدام"),
            ["Duplicate"] = ("Duplicate", "تکراری", "Duplikat", "Duplicado", "Doublon", "مكرر"),
            ["Group"] = ("Group", "گروه", "Gruppe", "Grupo", "Groupe", "مجموعة"),
            ["Relink"] = ("Relink", "پیوند مجدد", "Neu verknüpfen", "Volver a vincular", "Relier à nouveau", "إعادة الربط"),
            ["Selected"] = ("Selected", "انتخاب‌شده", "Ausgewählt", "Seleccionado", "Sélectionné", "محدد"),
            ["Download"] = ("Download", "دریافت", "Herunterladen", "Descargar", "Télécharger", "تنزيل"),
            ["Image"] = ("Image", "تصویر", "Bild", "Imagen", "Image", "صورة"),
            ["Display"] = ("Display", "نمایش", "Anzeige", "Mostrar", "Affichage", "عرض"),
            ["Card"] = ("Card", "کارت", "Karte", "Tarjeta", "Carte", "بطاقة"),
            ["Filter"] = ("Filter", "فیلتر", "Filter", "Filtro", "Filtre", "تصفية"),
            ["Local"] = ("Local", "محلی", "Lokal", "Local", "Local", "محلي"),
            ["Artwork"] = ("Artwork", "تصاویر هنری", "Bildmaterial", "Material gráfico", "Illustrations", "الأعمال الفنية"),
            ["Gallery"] = ("Gallery", "گالری", "Galerie", "Galería", "Galerie", "المعرض"),
            ["Comparison"] = ("Comparison", "مقایسه", "Vergleich", "Comparación", "Comparaison", "مقارنة"),
            ["Edition"] = ("Edition", "نسخه", "Ausgabe", "Edición", "Édition", "الإصدار"),
            ["Runtime"] = ("Runtime", "مدت زمان", "Laufzeit", "Duración", "Durée", "المدة"),
            ["Codec"] = ("Codec", "کدک", "Codec", "Códec", "Codec", "برنامج الترميز"),
            ["Version"] = ("Version", "نسخه", "Version", "Versión", "Version", "الإصدار"),
            ["Backup"] = ("Backup", "پشتیبان", "Sicherung", "Copia de seguridad", "Sauvegarde", "نسخة احتياطية"),
            ["Restore"] = ("Restore", "بازیابی", "Wiederherstellen", "Restaurar", "Restaurer", "استعادة"),
            ["Audit"] = ("Audit", "ممیزی", "Prüfung", "Auditoría", "Audit", "تدقيق"),
            ["Storage"] = ("Storage", "ذخیره‌سازی", "Speicher", "Almacenamiento", "Stockage", "التخزين"),
            ["Drive"] = ("Drive", "درایو", "Laufwerk", "Unidad", "Lecteur", "محرك"),
            ["Archive"] = ("Archive", "آرشیو", "Archiv", "Archivo", "Archive", "الأرشيف"),
            ["Schedule"] = ("Schedule", "برنامه", "Zeitplan", "Horario", "Calendrier", "الجدول"),
            ["Calendar"] = ("Calendar", "تقویم", "Kalender", "Calendario", "Calendrier", "التقويم"),
            ["Progress"] = ("Progress", "پیشرفت", "Fortschritt", "Progreso", "Progression", "التقدم"),
            ["Release"] = ("Release", "انتشار", "Veröffentlichung", "Estreno", "Sortie", "الإصدار"),
            ["Cast"] = ("Cast", "بازیگران", "Besetzung", "Reparto", "Distribution", "طاقم التمثيل"),
            ["Crew"] = ("Crew", "عوامل", "Crew", "Equipo", "Équipe", "طاقم العمل"),
            ["Writer"] = ("Writer", "نویسنده", "Drehbuchautor", "Guionista", "Scénariste", "كاتب"),
            ["Producer"] = ("Producer", "تهیه‌کننده", "Produzent", "Productor", "Producteur", "منتج"),
            ["Date"] = ("Date", "تاریخ", "Datum", "Fecha", "Date", "التاريخ"),
            ["Time"] = ("Time", "زمان", "Uhrzeit", "Hora", "Heure", "الوقت"),
            ["Month"] = ("Month", "ماه", "Monat", "Mes", "Mois", "الشهر"),
            ["Today"] = ("Today", "امروز", "Heute", "Hoy", "Aujourd’hui", "اليوم"),
            ["Upcoming"] = ("Upcoming", "پیش‌رو", "Bevorstehend", "Próximo", "À venir", "القادم"),
            ["Update"] = ("Update", "به‌روزرسانی", "Aktualisieren", "Actualizar", "Mettre à jour", "تحديث"),
            ["Analyze"] = ("Analyze", "تحلیل", "Analysieren", "Analizar", "Analyser", "تحليل"),
            ["Analysis"] = ("Analysis", "تحلیل", "Analyse", "Análisis", "Analyse", "التحليل"),
            ["Model"] = ("Model", "مدل", "Modell", "Modelo", "Modèle", "النموذج"),
            ["Connect"] = ("Connect", "اتصال", "Verbinden", "Conectar", "Connecter", "اتصال"),
            ["Test"] = ("Test", "آزمایش", "Test", "Prueba", "Test", "اختبار"),
            ["Connection"] = ("Connection", "اتصال", "Verbindung", "Conexión", "Connexion", "الاتصال"),
            ["Appearance"] = ("Appearance", "ظاهر", "Darstellung", "Apariencia", "Apparence", "المظهر"),
            ["Interface"] = ("Interface", "رابط کاربری", "Oberfläche", "Interfaz", "Interface", "الواجهة"),
            ["Font"] = ("Font", "فونت", "Schriftart", "Fuente", "Police", "الخط"),
            ["Generate"] = ("Generate", "ایجاد", "Erstellen", "Generar", "Générer", "إنشاء"),
            ["Open"] = ("Open", "باز کردن", "Öffnen", "Abrir", "Ouvrir", "فتح"),
            ["Start"] = ("Start", "شروع", "Starten", "Iniciar", "Démarrer", "بدء"),
            ["Unavailable"] = ("Unavailable", "در دسترس نیست", "Nicht verfügbar", "No disponible", "Indisponible", "غير متاح"),
            ["Found"] = ("Found", "پیدا شد", "Gefunden", "Encontrado", "Trouvé", "تم العثور"),
            ["New"] = ("New", "جدید", "Neu", "Nuevo", "Nouveau", "جديد"),
            ["Old"] = ("Old", "قدیمی", "Alt", "Antiguo", "Ancien", "قديم"),
            ["Current"] = ("Current", "فعلی", "Aktuell", "Actual", "Actuel", "الحالي"),
            ["Original"] = ("Original", "اصلی", "Original", "Original", "Original", "أصلي"),
            ["Target"] = ("Target", "مقصد", "Ziel", "Destino", "Cible", "الهدف"),
            ["Folder"] = ("Folder", "پوشه", "Ordner", "Carpeta", "Dossier", "مجلد"),
            ["Description"] = ("Description", "توضیحات", "Beschreibung", "Descripción", "Description", "الوصف"),
            ["Reason"] = ("Reason", "دلیل", "Grund", "Motivo", "Raison", "السبب"),
            ["Result"] = ("Result", "نتیجه", "Ergebnis", "Resultado", "Résultat", "النتيجة"),
            ["Results"] = ("Results", "نتایج", "Ergebnisse", "Resultados", "Résultats", "النتائج"),
            ["Summary"] = ("Summary", "خلاصه", "Zusammenfassung", "Resumen", "Résumé", "ملخص"),
            ["Recommended"] = ("Recommended", "پیشنهادی", "Empfohlen", "Recomendado", "Recommandé", "موصى به"),
            ["Comedy"] = ("Comedy", "کمدی", "Komödie", "Comedia", "Comédie", "كوميديا"),
            ["Family"] = ("Family", "خانوادگی", "Familie", "Familia", "Famille", "عائلي"),
            ["Animation"] = ("Animation", "انیمیشن", "Animation", "Animación", "Animation", "رسوم متحركة"),
            ["Adventure"] = ("Adventure", "ماجراجویی", "Abenteuer", "Aventura", "Aventure", "مغامرة"),
            ["Thriller"] = ("Thriller", "دلهره‌آور", "Thriller", "Suspense", "Thriller", "إثارة"),
            ["Mystery"] = ("Mystery", "معمایی", "Mystery", "Misterio", "Mystère", "غموض"),
            ["Crime"] = ("Crime", "جنایی", "Krimi", "Crimen", "Crime", "جريمة"),
            ["Fantasy"] = ("Fantasy", "فانتزی", "Fantasy", "Fantasía", "Fantastique", "خيال"),
            ["War"] = ("War", "جنگی", "Kriegsfilm", "Bélico", "Guerre", "حرب"),
            ["History"] = ("History", "تاریخی", "Geschichte", "Historia", "Histoire", "تاريخ"),
            ["Biography"] = ("Biography", "زندگی‌نامه", "Biografie", "Biografía", "Biographie", "سيرة ذاتية"),
            ["Documentary"] = ("Documentary", "مستند", "Dokumentarfilm", "Documental", "Documentaire", "وثائقي"),
            ["Music"] = ("Music", "موسیقی", "Musik", "Música", "Musique", "موسيقى"),
            ["Country"] = ("Country", "کشور", "Land", "País", "Pays", "البلد"),
            ["City"] = ("City", "شهر", "Stadt", "Ciudad", "Ville", "المدينة"),
            ["Region"] = ("Region", "منطقه", "Region", "Región", "Région", "المنطقة"),
            ["Headline"] = ("Headline", "عنوان اصلی", "Überschrift", "Titular", "Titre", "العنوان الرئيسي"),
            ["Borrower"] = ("Borrower", "امانت‌گیرنده", "Entleiher", "Prestatario", "Emprunteur", "المستعير"),
            ["Warnings"] = ("Warnings", "هشدارها", "Warnungen", "Advertencias", "Avertissements", "تحذيرات"),
            ["Files"] = ("Files", "فایل‌ها", "Dateien", "Archivos", "Fichiers", "الملفات"),
            ["Total"] = ("Total", "مجموع", "Gesamt", "Total", "Total", "الإجمالي"),
            ["Free"] = ("Free", "آزاد", "Frei", "Libre", "Libre", "متاح"),
            ["Normal"] = ("Normal", "عادی", "Normal", "Normal", "Normal", "عادي"),
            ["Good"] = ("Good", "خوب", "Gut", "Bueno", "Bon", "جيد"),
            ["Fair"] = ("Fair", "متوسط", "Mittelmäßig", "Regular", "Moyen", "مقبول"),
            ["Invalid"] = ("Invalid", "نامعتبر", "Ungültig", "No válido", "Invalide", "غير صالح"),
            ["Unanalyzed"] = ("Unanalyzed", "تحلیل‌نشده", "Nicht analysiert", "Sin analizar", "Non analysé", "غير محلل"),
            ["Manual"] = ("Manual", "دستی", "Manuell", "Manual", "Manuel", "يدوي"),
            ["Preferred"] = ("Preferred", "ترجیحی", "Bevorzugt", "Preferido", "Préféré", "مفضل"),
            ["Primary"] = ("Primary", "اصلی", "Primär", "Principal", "Principal", "أساسي"),
            ["Secondary"] = ("Secondary", "ثانویه", "Sekundär", "Secundario", "Secondaire", "ثانوي"),
            ["Select"] = ("Select", "انتخاب", "Auswählen", "Seleccionar", "Sélectionner", "اختيار"),
            ["Manage"] = ("Manage", "مدیریت", "Verwalten", "Gestionar", "Gérer", "إدارة"),
            ["Information"] = ("Information", "اطلاعات", "Informationen", "Información", "Informations", "معلومات"),
            ["Metadata"] = ("Metadata", "فراداده", "Metadaten", "Metadatos", "Métadonnées", "البيانات الوصفية"),
            ["Find"] = ("Find", "پیدا کردن", "Finden", "Encontrar", "Trouver", "بحث"),
            ["Similar"] = ("Similar", "مشابه", "Ähnlich", "Similar", "Similaire", "مشابه"),
            ["Priority"] = ("Priority", "اولویت", "Priorität", "Prioridad", "Priorité", "الأولوية"),
            ["Confidence"] = ("Confidence", "اطمینان", "Konfidenz", "Confianza", "Confiance", "الثقة"),
            ["Match"] = ("Match", "تطابق", "Übereinstimmung", "Coincidencia", "Correspondance", "مطابقة"),
            ["Unknown"] = ("Unknown", "نامشخص", "Unbekannt", "Desconocido", "Inconnu", "غير معروف"),
            ["Kind"] = ("Kind", "دسته", "Art", "Tipo", "Type", "النوع"),
            ["Format"] = ("Format", "قالب", "Format", "Formato", "Format", "التنسيق"),
            ["Department"] = ("Department", "بخش", "Abteilung", "Departamento", "Département", "القسم"),
            ["Severity"] = ("Severity", "شدت", "Schweregrad", "Gravedad", "Gravité", "الخطورة"),
            ["Field"] = ("Field", "فیلد", "Feld", "Campo", "Champ", "الحقل"),
            ["Changed"] = ("Changed", "تغییر کرد", "Geändert", "Cambiado", "Modifié", "تم التغيير"),
            ["Character"] = ("Character", "شخصیت", "Figur", "Personaje", "Personnage", "الشخصية"),
            ["Relationship"] = ("Relationship", "ارتباط", "Beziehung", "Relación", "Relation", "العلاقة"),
            ["Related"] = ("Related", "مرتبط", "Verwandt", "Relacionado", "Associé", "مرتبط"),
            ["Sequel"] = ("Sequel", "دنباله", "Fortsetzung", "Secuela", "Suite", "جزء لاحق"),
            ["Prequel"] = ("Prequel", "پیش‌درآمد", "Vorgeschichte", "Precuelas", "Préquelle", "جزء سابق"),
            ["Remake"] = ("Remake", "بازسازی", "Neuverfilmung", "Remake", "Remake", "إعادة إنتاج"),
            ["Reboot"] = ("Reboot", "بازآفرینی", "Neustart", "Reinicio", "Redémarrage", "إعادة إطلاق"),
            ["SpinOff"] = ("Spin-off", "اثر فرعی", "Spin-off", "Derivado", "Dérivé", "عمل مشتق"),
            ["SharedUniverse"] = ("Shared universe", "جهان مشترک", "Gemeinsames Universum", "Universo compartido", "Univers partagé", "عالم مشترك"),
            ["Episodes"] = ("Episodes", "قسمت‌ها", "Episoden", "Episodios", "Épisodes", "الحلقات"),
            ["Seasons"] = ("Seasons", "فصل‌ها", "Staffeln", "Temporadas", "Saisons", "المواسم"),
            ["Container"] = ("Container", "ظرف فایل", "Container", "Contenedor", "Conteneur", "الحاوية"),
            ["Audio tracks"] = ("Audio tracks", "ترک‌های صوتی", "Audiospuren", "Pistas de audio", "Pistes audio", "مسارات الصوت"),
            ["Delete selected"] = ("Delete selected", "حذف موارد انتخاب‌شده", "Ausgewählte löschen", "Eliminar seleccionados", "Supprimer la sélection", "حذف المحدد"),
            ["Use current position"] = ("Use current position", "استفاده از موقعیت فعلی", "Aktuelle Position verwenden", "Usar posición actual", "Utiliser la position actuelle", "استخدام الموضع الحالي"),
            ["Scan & verify"] = ("Scan & verify", "اسکن و بررسی", "Scannen & prüfen", "Escanear y verificar", "Analyser et vérifier", "فحص وتحقق"),
            ["Problems only"] = ("Problems only", "فقط مشکلات", "Nur Probleme", "Solo problemas", "Problèmes uniquement", "المشكلات فقط"),
            ["Disk usage"] = ("Disk usage", "مصرف دیسک", "Speicherplatznutzung", "Uso del disco", "Utilisation du disque", "استخدام القرص"),
            ["Run a scan to verify files."] = ("Run a scan to verify files.", "برای بررسی فایل‌ها اسکن را اجرا کنید.", "Führen Sie einen Scan zur Dateiüberprüfung aus.", "Ejecute un análisis para verificar los archivos.", "Lancez une analyse pour vérifier les fichiers.", "قم بتشغيل فحص للتحقق من الملفات."),
            ["Remove missing record"] = ("Remove missing record", "حذف رکورد فایل گمشده", "Fehlenden Eintrag entfernen", "Eliminar registro ausente", "Supprimer l’entrée manquante", "إزالة السجل المفقود"),
            ["Search by image type, source, language, person or filename"] = ("Search by image type, source, language, person or filename", "جستجو براساس نوع تصویر، منبع، زبان، شخص یا نام فایل", "Nach Bildtyp, Quelle, Sprache, Person oder Dateiname suchen", "Buscar por tipo de imagen, fuente, idioma, persona o nombre de archivo", "Rechercher par type d’image, source, langue, personne ou nom de fichier", "ابحث حسب نوع الصورة أو المصدر أو اللغة أو الشخص أو اسم الملف"),
            ["Select an image to view its details."] = ("Select an image to view its details.", "برای مشاهده جزئیات، یک تصویر انتخاب کنید.", "Wählen Sie ein Bild aus, um Details anzuzeigen.", "Seleccione una imagen para ver sus detalles.", "Sélectionnez une image pour afficher ses détails.", "حدد صورة لعرض تفاصيلها."),
            ["Your library is empty"] = ("Your library is empty", "کتابخانه شما خالی است", "Ihre Bibliothek ist leer", "Tu biblioteca está vacía", "Votre bibliothèque est vide", "مكتبتك فارغة"),
            ["No files have been changed."] = ("No files have been changed.", "هیچ فایلی تغییر نکرده است.", "Es wurden keine Dateien geändert.", "No se ha modificado ningún archivo.", "Aucun fichier n’a été modifié.", "لم يتم تغيير أي ملفات."),
            ["No scan has been run yet."] = ("No scan has been run yet.", "هنوز اسکن اجرا نشده است.", "Es wurde noch kein Scan ausgeführt.", "Aún no se ha ejecutado ningún análisis.", "Aucune analyse n’a encore été exécutée.", "لم يتم تشغيل أي فحص بعد."),
            ["Yearly Cinema Wrapped"] = ("Yearly Cinema Wrapped", "گزارش سالانه سینمایی", "Jahresrückblick Kino", "Resumen cinematográfico anual", "Récap cinéma annuel", "ملخص السينما السنوي"),
            ["YOUR CINEMA YEAR"] = ("YOUR CINEMA YEAR", "سال سینمایی شما", "DEIN KINOJAHR", "TU AÑO DE CINE", "VOTRE ANNÉE CINÉMA", "عامك السينمائي"),
            ["A personal look back at your year in movies"] = ("A personal look back at your year in movies", "مروری شخصی بر سال سینمایی شما", "Ein persönlicher Rückblick auf dein Filmjahr", "Un repaso personal a tu año de películas", "Un retour personnel sur votre année de films", "نظرة شخصية على عامك مع الأفلام"),
            ["MOVIES WATCHED"] = ("MOVIES WATCHED", "فیلم‌های تماشا‌شده", "ANGEGSEHENE FILME", "PELÍCULAS VISTAS", "FILMS VUS", "الأفلام التي شاهدتها"),
            ["WATCH TIME"] = ("WATCH TIME", "زمان تماشا", "SEHZEIT", "TIEMPO DE VISIONADO", "TEMPS DE VISIONNAGE", "وقت المشاهدة"),
            ["WATCH SESSIONS"] = ("WATCH SESSIONS", "دفعات تماشا", "SEHSESSIONS", "SESIONES", "SESSIONS", "جلسات المشاهدة"),
            ["TOP GENRE"] = ("TOP GENRE", "ژانر محبوب", "TOP-GENRE", "GÉNERO PRINCIPAL", "GENRE PRINCIPAL", "النوع المفضل"),
            ["YOUR CINEMA SIGNATURE"] = ("YOUR CINEMA SIGNATURE", "امضای سینمایی شما", "DEINE FILMSIGNATUR", "TU FIRMA CINEMATOGRÁFICA", "VOTRE SIGNATURE CINÉMATOGRAPHIQUE", "بصمتك السينمائية"),
            ["Most watched actor"] = ("Most watched actor", "پرتکرارترین بازیگر", "Meistgesehener Schauspieler", "Actor más visto", "Acteur le plus vu", "الممثل الأكثر مشاهدة"),
            ["Favorite director"] = ("Favorite director", "کارگردان محبوب", "Lieblingsregisseur", "Director favorito", "Réalisateur préféré", "المخرج المفضل"),
            ["Highest personal rating"] = ("Highest personal rating", "بالاترین امتیاز شخصی", "Höchste persönliche Bewertung", "Mayor puntuación personal", "Meilleure note personnelle", "أعلى تقييم شخصي"),
            ["Busiest month"] = ("Busiest month", "پرمشاهده‌ترین ماه", "Aktivster Monat", "Mes más activo", "Mois le plus actif", "الشهر الأكثر نشاطاً"),
            ["Building your yearly cinema recap…"] = ("Building your yearly cinema recap…", "در حال ساخت گزارش سالانه سینمایی…", "Dein Kino-Jahresrückblick wird erstellt…", "Creando tu resumen cinematográfico anual…", "Création de votre récapitulatif cinéma annuel…", "جارٍ إنشاء ملخصك السينمائي السنوي…"),
            ["No watch-history records were found for this year."] = ("No watch-history records were found for this year.", "برای این سال سابقه تماشایی ثبت نشده است.", "Für dieses Jahr wurden keine Wiedergabeverläufe gefunden.", "No se encontraron registros de visualización para este año.", "Aucun historique de visionnage trouvé pour cette année.", "لم يتم العثور على سجل مشاهدة لهذا العام."),
            ["English"] = ("English", "انگلیسی", "Englisch", "Inglés", "Anglais", "الإنجليزية"),
            ["Persian"] = ("Persian", "فارسی", "Persisch", "Persa", "Persan", "الفارسية"),
            ["Label"] = ("Label", "برچسب", "Bezeichnung", "Etiqueta", "Libellé", "التسمية"),
            ["Media"] = ("Media", "رسانه", "Medien", "Medios", "Médias", "الوسائط"),
            ["Recommendation"] = ("Recommendation", "پیشنهاد", "Empfehlung", "Recomendación", "Recommandation", "التوصية"),
            ["Carousel"] = ("Carousel", "چرخ‌وفلک", "Karussell", "Carrusel", "Carrousel", "عرض دوار"),
            ["Forced"] = ("Forced", "اجباری", "Erzwungen", "Forzado", "Forcé", "إجباري"),
            ["Other"] = ("Other", "سایر", "Andere", "Otros", "Autre", "أخرى"),
            ["Finding"] = ("Finding", "یافته", "Befund", "Hallazgo", "Résultat", "نتيجة"),
            ["Video"] = ("Video", "ویدئو", "Video", "Vídeo", "Vidéo", "فيديو"),
            ["Dubbed"] = ("Dubbed", "دوبله‌شده", "Synchronisiert", "Doblado", "Doublé", "مدبلج"),
            ["Scan folder"] = ("Scan folder", "اسکن پوشه", "Ordner scannen", "Escanear carpeta", "Analyser le dossier", "فحص المجلد"),
            ["Scan now"] = ("Scan now", "اسکن کن", "Jetzt scannen", "Escanear ahora", "Analyser maintenant", "افحص الآن"),
            ["Duplicate groups"] = ("Duplicate groups", "گروه‌های تکراری", "Duplikatgruppen", "Grupos duplicados", "Groupes de doublons", "مجموعات مكررة"),
            ["Episode title"] = ("Episode title", "عنوان قسمت", "Episodentitel", "Título del episodio", "Titre de l’épisode", "عنوان الحلقة"),
            ["Completed"] = ("Completed", "تکمیل‌شده", "Abgeschlossen", "Completado", "Terminé", "مكتمل"),
            ["Birth date"] = ("Birth date", "تاریخ تولد", "Geburtsdatum", "Fecha de nacimiento", "Date de naissance", "تاريخ الميلاد"),
            ["Cinematographer"] = ("Cinematographer", "مدیر فیلم‌برداری", "Kameramann", "Director de fotografía", "Directeur de la photographie", "مدير التصوير"),
            ["Composer"] = ("Composer", "آهنگساز", "Komponist", "Compositor", "Compositeur", "الملحن"),
            ["Editor"] = ("Editor", "تدوینگر", "Editor", "Montador", "Monteur", "المونتير"),
            ["Credit"] = ("Credit", "اعتبار", "Mitwirkung", "Crédito", "Crédit", "اعتماد"),
            ["Preview"] = ("Preview", "پیش‌نمایش", "Vorschau", "Vista previa", "Aperçu", "معاينة"),
            ["Credits"] = ("Credits", "عوامل", "Mitwirkende", "Créditos", "Crédits", "طاقم العمل"),
            ["Nominations"] = ("Nominations", "نامزدی‌ها", "Nominierungen", "Nominaciones", "Nominations", "الترشيحات"),
            ["Grid"] = ("Grid", "شبکه", "Raster", "Cuadrícula", "Grille", "شبكة"),
            ["Captures"] = ("Captures", "تصاویر ثبت‌شده", "Aufnahmen", "Capturas", "Captures", "اللقطات"),
            ["Rank"] = ("Rank", "رتبه", "Rang", "Clasificación", "Rang", "الترتيب"),
            ["Old value"] = ("Old value", "مقدار قبلی", "Alter Wert", "Valor anterior", "Ancienne valeur", "القيمة السابقة"),
            ["New value"] = ("New value", "مقدار جدید", "Neuer Wert", "Valor nuevo", "Nouvelle valeur", "القيمة الجديدة"),
            ["Organization"] = ("Organization", "سازمان", "Organisation", "Organización", "Organisation", "المنظمة"),
            ["Recipient"] = ("Recipient", "دریافت‌کننده", "Empfänger", "Destinatario", "Destinataire", "المستلم"),
            ["Exact duplicate"] = ("Exact duplicate", "تکراری دقیق", "Exaktes Duplikat", "Duplicado exacto", "Doublon exact", "نسخة مكررة مطابقة"),
            ["Current path"] = ("Current path", "مسیر فعلی", "Aktueller Pfad", "Ruta actual", "Chemin actuel", "المسار الحالي"),
            ["Analyze again"] = ("Analyze again", "تحلیل دوباره", "Erneut analysieren", "Analizar de nuevo", "Analyser à nouveau", "حلل مرة أخرى"),
            ["Assessment"] = ("Assessment", "ارزیابی", "Bewertung", "Evaluación", "Évaluation", "التقييم"),
            ["Captured"] = ("Captured", "ثبت‌شده", "Erfasst", "Capturado", "Capturé", "تم الالتقاط"),
            ["Event"] = ("Event", "رویداد", "Ereignis", "Evento", "Événement", "حدث"),
            ["Potential recovery"] = ("Potential recovery", "بازیابی احتمالی", "Mögliche Wiederherstellung", "Recuperación potencial", "Récupération potentielle", "استرداد محتمل"),
            ["Hash"] = ("Hash", "هش", "Hash", "Hash", "Hachage", "بصمة"),
            ["Arabic"] = ("Arabic", "عربی", "Arabisch", "Árabe", "Arabe", "العربية"),
            ["German"] = ("German", "آلمانی", "Deutsch", "Alemán", "Allemand", "الألمانية"),
            ["French"] = ("French", "فرانسوی", "Französisch", "Francés", "Français", "الفرنسية"),
            ["Spanish"] = ("Spanish", "اسپانیایی", "Spanisch", "Español", "Espagnol", "الإسبانية"),
            ["Display name"] = ("Display name", "نام نمایشی", "Anzeigename", "Nombre visible", "Nom affiché", "اسم العرض"),
            ["Role"] = ("Role", "نقش", "Rolle", "Rol", "Rôle", "الدور"),
            ["Job"] = ("Job", "سمت", "Aufgabe", "Cargo", "Fonction", "المهمة"),
            ["Person"] = ("Person", "شخص", "Person", "Persona", "Personne", "شخص"),
            ["Browse..."] = ("Browse...", "مرور...", "Durchsuchen...", "Examinar...", "Parcourir...", "استعراض..."),
            ["Custom"] = ("Custom", "سفارشی", "Benutzerdefiniert", "Personalizado", "Personnalisé", "مخصص"),
            ["Warm"] = ("Warm", "گرم", "Warm", "Cálido", "Chaud", "دافئ"),
            ["Emerald"] = ("Emerald", "زمردی", "Smaragd", "Esmeralda", "Émeraude", "زمردي"),
            ["Minimal"] = ("Minimal", "مینیمال", "Minimal", "Minimalista", "Minimaliste", "بسيط"),
            ["Noir"] = ("Noir", "نوآر", "Noir", "Noir", "Noir", "نوار"),
            ["Vibrant"] = ("Vibrant", "پررنگ", "Lebendig", "Vibrante", "Vif", "زاهي"),
            ["Classic"] = ("Classic", "کلاسیک", "Klassisch", "Clásico", "Classique", "كلاسيكي"),
            ["From"] = ("From", "از", "Von", "Desde", "De", "من"),
            ["To"] = ("To", "تا", "Bis", "Hasta", "À", "إلى"),
            ["Country code/name"] = ("Country code/name", "کد/نام کشور", "Ländercode/-name", "Código/nombre del país", "Code/nom du pays", "رمز/اسم البلد"),
            ["Release year"] = ("Release year", "سال انتشار", "Erscheinungsjahr", "Año de estreno", "Année de sortie", "سنة الإصدار"),
            ["All categories"] = ("All categories", "همه دسته‌ها", "Alle Kategorien", "Todas las categorías", "Toutes les catégories", "كل الفئات"),
            ["All findings"] = ("All findings", "همه یافته‌ها", "Alle Befunde", "Todos los hallazgos", "Tous les résultats", "كل النتائج"),
            ["Find exact duplicates…"] = ("Find exact duplicates…", "یافتن موارد تکراری دقیق…", "Exakte Duplikate finden…", "Buscar duplicados exactos…", "Trouver les doublons exacts…", "العثور على النسخ المكررة المطابقة…"),
            ["Loading subtitle…"] = ("Loading subtitle…", "در حال بارگذاری زیرنویس…", "Untertitel werden geladen…", "Cargando subtítulo…", "Chargement du sous-titre…", "جارٍ تحميل الترجمة…"),
            ["Storage root"] = ("Storage root", "ریشه ذخیره‌سازی", "Speicherstamm", "Raíz de almacenamiento", "Racine de stockage", "جذر التخزين"),
            ["Start monitoring"] = ("Start monitoring", "شروع پایش", "Überwachung starten", "Iniciar supervisión", "Démarrer la surveillance", "بدء المراقبة"),
            ["Refresh audit history"] = ("Refresh audit history", "تازه‌سازی تاریخچه ممیزی", "Auditverlauf aktualisieren", "Actualizar historial de auditoría", "Actualiser l’historique d’audit", "تحديث سجل التدقيق"),
            ["Verify backup"] = ("Verify backup", "بررسی پشتیبان", "Sicherung überprüfen", "Verificar copia", "Vérifier la sauvegarde", "التحقق من النسخة الاحتياطية"),
            ["Restore backup"] = ("Restore backup", "بازیابی پشتیبان", "Sicherung wiederherstellen", "Restaurar copia", "Restaurer la sauvegarde", "استعادة النسخة الاحتياطية"),
            ["Movie Comparison"] = ("Movie Comparison", "مقایسه فیلم", "Filmvergleich", "Comparación de películas", "Comparaison de films", "مقارنة الأفلام"),
            ["Compare two"] = ("Compare two", "مقایسه دو فیلم", "Zwei vergleichen", "Comparar dos", "Comparer deux", "مقارنة فيلمين"),
            ["Compare two movies side by side"] = ("Compare two movies side by side", "مقایسه دو فیلم در کنار هم", "Zwei Filme nebeneinander vergleichen", "Comparar dos películas en paralelo", "Comparer deux films côte à côte", "قارن فيلمين جنباً إلى جنب"),
            ["MOVIE FACE-OFF"] = ("MOVIE FACE-OFF", "رویارویی فیلم‌ها", "FILM-DUELL", "DUELO DE PELÍCULAS", "DUEL DE FILMS", "مواجهة الأفلام"),
            ["Select exactly two movies to compare."] = ("Select exactly two movies to compare.", "برای مقایسه دقیقاً دو فیلم انتخاب کنید.", "Wählen Sie genau zwei Filme zum Vergleichen aus.", "Seleccione exactamente dos películas para comparar.", "Sélectionnez exactement deux films à comparer.", "حدد فيلمين بالضبط للمقارنة."),
            ["Comparison uses metadata stored in your local library."] = ("Comparison uses metadata stored in your local library.", "مقایسه از اطلاعات ذخیره‌شده در کتابخانه محلی شما استفاده می‌کند.", "Der Vergleich verwendet Metadaten aus Ihrer lokalen Bibliothek.", "La comparación utiliza metadatos guardados en tu biblioteca local.", "La comparaison utilise les métadonnées de votre bibliothèque locale.", "تستخدم المقارنة البيانات الوصفية المحفوظة في مكتبتك المحلية."),
            ["Personal Cinema Statistics"] = ("Personal Cinema Statistics", "آمار سینمایی شخصی", "Persönliche Filmstatistik", "Estadísticas de cine personales", "Statistiques cinéma personnelles", "إحصاءات السينما الشخصية"),
            ["Compare two selected movies"] = ("Compare two selected movies", "مقایسه دو فیلم انتخاب‌شده", "Zwei ausgewählte Filme vergleichen", "Comparar dos películas seleccionadas", "Comparer deux films sélectionnés", "قارن فيلمين محددين"),
            ["No personal rating recorded"] = ("No personal rating recorded", "هنوز امتیاز شخصی ثبت نشده است", "Noch keine persönliche Bewertung vorhanden", "No hay valoración personal registrada", "Aucune note personnelle enregistrée", "لم يتم تسجيل تقييم شخصي"),
            ["Your recap is based on saved watch-history records for the selected profile."] = ("Your recap is based on saved watch-history records for the selected profile.", "این گزارش براساس سوابق تماشای ذخیره‌شده برای پروفایل انتخابی تهیه شده است.", "Dein Rückblick basiert auf gespeicherten Wiedergabeverläufen des ausgewählten Profils.", "Tu resumen se basa en el historial guardado del perfil seleccionado.", "Votre récapitulatif repose sur l’historique enregistré du profil sélectionné.", "يعتمد ملخصك على سجل المشاهدة المحفوظ للملف المحدد"),
            ["Personal rating"] = ("Personal rating", "امتیاز شخصی", "Persönliche Bewertung", "Valoración personal", "Note personnelle", "التقييم الشخصي"),
            ["Original language"] = ("Original language", "زبان اصلی", "Originalsprache", "Idioma original", "Langue originale", "اللغة الأصلية"),
            ["Age rating"] = ("Age rating", "رده‌بندی سنی", "Altersfreigabe", "Clasificación por edad", "Classification par âge", "التصنيف العمري"),
            ["Rotten Tomatoes Critics"] = ("Rotten Tomatoes Critics", "منتقدان Rotten Tomatoes", "Rotten-Tomatoes-Kritiker", "Crítica de Rotten Tomatoes", "Critiques Rotten Tomatoes", "نقاد Rotten Tomatoes"),
            ["Rotten Tomatoes Audience"] = ("Rotten Tomatoes Audience", "مخاطبان Rotten Tomatoes", "Rotten-Tomatoes-Publikum", "Audiencia de Rotten Tomatoes", "Public Rotten Tomatoes", "جمهور Rotten Tomatoes"),
            ["Versions"] = ("Versions", "نسخه‌ها", "Versionen", "Versiones", "Versions", "الإصدارات"),
            ["Add credit"] = ("Add credit", "افزودن سابقه", "Credit hinzufügen", "Añadir crédito", "Ajouter un crédit", "إضافة رصيد"),
            ["Add movie"] = ("Add movie", "افزودن فیلم", "Film hinzufügen", "Añadir película", "Ajouter un film", "إضافة فيلم"),
            ["Add person"] = ("Add person", "افزودن شخص", "Person hinzufügen", "Añadir persona", "Ajouter une personne", "إضافة شخص"),
            ["Add edition"] = ("Add edition", "افزودن نسخه", "Ausgabe hinzufügen", "Añadir edición", "Ajouter une édition", "إضافة إصدار"),
            ["Add audio track"] = ("Add audio track", "افزودن ترک صدا", "Audiospur hinzufügen", "Añadir pista de audio", "Ajouter une piste audio", "إضافة مسار صوتي"),
            ["Add subtitle file"] = ("Add subtitle file", "افزودن فایل زیرنویس", "Untertiteldatei hinzufügen", "Añadir archivo de subtítulos", "Ajouter un fichier de sous-titres", "إضافة ملف ترجمة"),
            ["Add selected"] = ("Add selected", "افزودن موارد انتخاب‌شده", "Auswahl hinzufügen", "Añadir selección", "Ajouter la sélection", "إضافة المحدد"),
            ["Add folder"] = ("Add folder", "افزودن پوشه", "Ordner hinzufügen", "Añadir carpeta", "Ajouter un dossier", "إضافة مجلد"),
            ["Add location"] = ("Add location", "افزودن مکان", "Standort hinzufügen", "Añadir ubicación", "Ajouter un emplacement", "إضافة موقع"),
            ["Add relationship"] = ("Add relationship", "افزودن ارتباط", "Beziehung hinzufügen", "Añadir relación", "Ajouter une relation", "إضافة علاقة"),
            ["Add to planner"] = ("Add to planner", "افزودن به برنامه‌ریز", "Zum Planer hinzufügen", "Añadir al planificador", "Ajouter au planificateur", "إضافة إلى المخطط"),
            ["Add to acquisition queue"] = ("Add to acquisition queue", "افزودن به صف تهیه", "Zur Beschaffungsliste hinzufügen", "Añadir a la cola de adquisición", "Ajouter à la file d’acquisition", "إضافة إلى قائمة الاقتناء"),
            ["Add selected to migration queue"] = ("Add selected to migration queue", "افزودن موارد انتخاب‌شده به صف انتقال", "Auswahl zur Migrationswarteschlange hinzufügen", "Añadir selección a la cola de migración", "Ajouter la sélection à la file de migration", "إضافة المحدد إلى قائمة الترحيل"),
            ["Administrator"] = ("Administrator", "مدیر", "Administrator", "Administrador", "Administrateur", "مسؤول"),
            ["Acquisition queue"] = ("Acquisition queue", "صف تهیه", "Beschaffungswarteschlange", "Cola de adquisición", "File d’acquisition", "قائمة الاقتناء"),
            ["Active time"] = ("Active time", "زمان فعال", "Aktive Zeit", "Tiempo activo", "Temps actif", "الوقت النشط"),
            ["Actor / Director"] = ("Actor / Director", "بازیگر / کارگردان", "Schauspieler / Regisseur", "Actor / Director", "Acteur / Réalisateur", "ممثل / مخرج"),
            ["Actor Image Gallery"] = ("Actor Image Gallery", "گالری تصاویر بازیگران", "Bildergalerie der Schauspieler", "Galería de imágenes de actores", "Galerie d’images des acteurs", "معرض صور الممثلين"),
            ["Air date"] = ("Air date", "تاریخ پخش", "Ausstrahlungsdatum", "Fecha de emisión", "Date de diffusion", "تاريخ العرض"),
            ["All entities"] = ("All entities", "همه موجودیت‌ها", "Alle Entitäten", "Todas las entidades", "Toutes les entités", "كل العناصر"),
            ["All languages"] = ("All languages", "همه زبان‌ها", "Alle Sprachen", "Todos los idiomas", "Toutes les langues", "كل اللغات"),
            ["All media"] = ("All media", "همه رسانه‌ها", "Alle Medien", "Todos los medios", "Tous les médias", "كل الوسائط"),
            ["All priorities"] = ("All priorities", "همه اولویت‌ها", "Alle Prioritäten", "Todas las prioridades", "Toutes les priorités", "كل الأولويات"),
            ["All quality"] = ("All quality", "همه کیفیت‌ها", "Alle Qualitätsstufen", "Todas las calidades", "Toutes les qualités", "كل مستويات الجودة"),
            ["All statuses"] = ("All statuses", "همه وضعیت‌ها", "Alle Status", "Todos los estados", "Tous les statuts", "كل الحالات"),
            ["All types"] = ("All types", "همه انواع", "Alle Typen", "Todos los tipos", "Tous les types", "كل الأنواع"),
            ["All upcoming"] = ("All upcoming", "همه موارد آینده", "Alle kommenden", "Todos los próximos", "Tous les éléments à venir", "كل العناصر القادمة"),
            ["Alternate versions"] = ("Alternate versions", "نسخه‌های جایگزین", "Alternative Versionen", "Versiones alternativas", "Versions alternatives", "إصدارات بديلة"),
            ["Analysis / Notes"] = ("Analysis / Notes", "تحلیل / یادداشت‌ها", "Analyse / Notizen", "Análisis / Notas", "Analyse / Notes", "التحليل / الملاحظات"),
            ["Analytics dashboard"] = ("Analytics dashboard", "داشبورد تحلیل‌ها", "Analyse-Dashboard", "Panel de análisis", "Tableau de bord analytique", "لوحة التحليلات"),
            ["Analyze duplicates"] = ("Analyze duplicates", "تحلیل موارد تکراری", "Duplikate analysieren", "Analizar duplicados", "Analyser les doublons", "تحليل العناصر المكررة"),
            ["Analyze health"] = ("Analyze health", "بررسی سلامت", "Zustand analysieren", "Analizar estado", "Analyser l’état", "تحليل الحالة"),
            ["Analyze with Ollama"] = ("Analyze with Ollama", "تحلیل با Ollama", "Mit Ollama analysieren", "Analizar con Ollama", "Analyser avec Ollama", "التحليل باستخدام Ollama"),
            ["Apply & Save"] = ("Apply & Save", "اعمال و ذخیره", "Anwenden und speichern", "Aplicar y guardar", "Appliquer et enregistrer", "تطبيق وحفظ"),
            ["Apply selected repairs"] = ("Apply selected repairs", "اعمال تعمیرات انتخاب‌شده", "Ausgewählte Reparaturen anwenden", "Aplicar reparaciones seleccionadas", "Appliquer les réparations sélectionnées", "تطبيق الإصلاحات المحددة"),
            ["Apply selected suggestion"] = ("Apply selected suggestion", "اعمال پیشنهاد انتخاب‌شده", "Ausgewählten Vorschlag anwenden", "Aplicar sugerencia seleccionada", "Appliquer la suggestion sélectionnée", "تطبيق الاقتراح المحدد"),
            ["Approve selected draft"] = ("Approve selected draft", "تأیید پیش‌نویس انتخاب‌شده", "Ausgewählten Entwurf genehmigen", "Aprobar borrador seleccionado", "Approuver le brouillon sélectionné", "اعتماد المسودة المحددة"),
            ["Approved"] = ("Approved", "تأییدشده", "Genehmigt", "Aprobado", "Approuvé", "تمت الموافقة"),
            ["Artwork issues"] = ("Artwork issues", "مشکلات تصاویر و پوسترها", "Artwork-Probleme", "Problemas de material gráfico", "Problèmes d’illustration", "مشكلات الأعمال الفنية"),
            ["Assign archive location"] = ("Assign archive location", "تعیین محل آرشیو", "Archivstandort zuweisen", "Asignar ubicación de archivo", "Attribuer un emplacement d’archive", "تعيين موقع الأرشيف"),
            ["Assign file to edition"] = ("Assign file to edition", "اختصاص فایل به نسخه", "Datei einer Ausgabe zuweisen", "Asignar archivo a edición", "Associer le fichier à une édition", "تعيين الملف للإصدار"),
            ["Audio bitrate"] = ("Audio bitrate", "بیت‌ریت صدا", "Audio-Bitrate", "Tasa de bits de audio", "Débit audio", "معدل بت الصوت"),
            ["Audio language"] = ("Audio language", "زبان صدا", "Audiosprache", "Idioma de audio", "Langue audio", "لغة الصوت"),
            ["Availability"] = ("Availability", "در دسترس بودن", "Verfügbarkeit", "Disponibilidad", "Disponibilité", "التوفر"),
            ["Available space"] = ("Available space", "فضای در دسترس", "Verfügbarer Speicherplatz", "Espacio disponible", "Espace disponible", "المساحة المتاحة"),
            ["Average read latency"] = ("Average read latency", "میانگین تأخیر خواندن", "Durchschnittliche Leselatenz", "Latencia media de lectura", "Latence moyenne de lecture", "متوسط زمن القراءة"),
            ["Average write latency"] = ("Average write latency", "میانگین تأخیر نوشتن", "Durchschnittliche Schreiblatenz", "Latencia media de escritura", "Latence moyenne d’écriture", "متوسط زمن الكتابة"),
            ["Awards & Nominations"] = ("Awards & Nominations", "جوایز و نامزدی‌ها", "Auszeichnungen und Nominierungen", "Premios y nominaciones", "Prix et nominations", "الجوائز والترشيحات"),
            ["Backup & Recovery"] = ("Backup & Recovery", "پشتیبان‌گیری و بازیابی", "Sicherung und Wiederherstellung", "Copia de seguridad y recuperación", "Sauvegarde et restauration", "النسخ الاحتياطي والاستعادة"),
            ["Backup password"] = ("Backup password", "رمز عبور پشتیبان", "Backup-Passwort", "Contraseña de copia de seguridad", "Mot de passe de sauvegarde", "كلمة مرور النسخة الاحتياطية"),
            ["Batch migration queue"] = ("Batch migration queue", "صف انتقال گروهی", "Stapel-Migrationswarteschlange", "Cola de migración por lotes", "File de migration par lots", "قائمة ترحيل مجمعة"),
            ["Best quality"] = ("Best quality", "بهترین کیفیت", "Beste Qualität", "Mejor calidad", "Meilleure qualité", "أفضل جودة"),
            ["Bookmark scene"] = ("Bookmark scene", "نشان‌گذاری صحنه", "Szene markieren", "Marcar escena", "Marquer la scène", "إضافة علامة للمشهد"),
            ["Build plan"] = ("Build plan", "ساخت برنامه", "Plan erstellen", "Crear plan", "Créer un plan", "إنشاء خطة"),
            ["Build preview"] = ("Build preview", "ساخت پیش‌نمایش", "Vorschau erstellen", "Crear vista previa", "Créer un aperçu", "إنشاء معاينة"),
            ["Cache directory"] = ("Cache directory", "پوشه کش", "Cache-Verzeichnis", "Directorio de caché", "Répertoire du cache", "مجلد التخزين المؤقت"),
            ["Cache limit (MB)"] = ("Cache limit (MB)", "محدودیت کش (مگابایت)", "Cache-Limit (MB)", "Límite de caché (MB)", "Limite du cache (Mo)", "حد التخزين المؤقت (MB)"),
            ["Calculate SHA-256"] = ("Calculate SHA-256", "محاسبه SHA-256", "SHA-256 berechnen", "Calcular SHA-256", "Calculer SHA-256", "حساب SHA-256"),
            ["Capacity"] = ("Capacity", "ظرفیت", "Kapazität", "Capacidad", "Capacité", "السعة"),
            ["Career overview"] = ("Career overview", "نمای کلی کارنامه هنری", "Karriereübersicht", "Resumen de carrera", "Aperçu de carrière", "نظرة عامة على المسيرة"),
            ["Career timeline"] = ("Career timeline", "خط زمانی فعالیت هنری", "Karriere-Zeitachse", "Cronología profesional", "Chronologie de carrière", "الجدول الزمني للمسيرة"),
            ["Cast & crew"] = ("Cast & crew", "بازیگران و عوامل", "Besetzung und Crew", "Reparto y equipo", "Distribution et équipe", "طاقم التمثيل والعمل"),
            ["Catalog files & preview"] = ("Catalog files & preview", "فهرست فایل‌ها و پیش‌نمایش", "Dateien katalogisieren und Vorschau", "Catalogar archivos y vista previa", "Cataloguer les fichiers et aperçu", "فهرسة الملفات والمعاينة"),
            ["Change history"] = ("Change history", "تاریخچه تغییرات", "Änderungsverlauf", "Historial de cambios", "Historique des modifications", "سجل التغييرات"),
            ["Choose source"] = ("Choose source", "انتخاب منبع", "Quelle auswählen", "Elegir origen", "Choisir la source", "اختيار المصدر"),
            ["Clear cache"] = ("Clear cache", "پاک‌سازی کش", "Cache leeren", "Borrar caché", "Vider le cache", "مسح ذاكرة التخزين المؤقت"),
            ["Clear history"] = ("Clear history", "پاک‌سازی تاریخچه", "Verlauf löschen", "Borrar historial", "Effacer l’historique", "مسح السجل"),
            ["Clear selection"] = ("Clear selection", "لغو انتخاب", "Auswahl aufheben", "Borrar selección", "Effacer la sélection", "إلغاء التحديد"),
            ["Cold"] = ("Cold", "سرد", "Kalt", "Frío", "Froid", "بارد"),
            ["Collection details"] = ("Collection details", "جزئیات مجموعه", "Sammlungsdetails", "Detalles de colección", "Détails de la collection", "تفاصيل المجموعة"),
            ["Command Center"] = ("Command Center", "مرکز فرماندهی", "Kommandozentrale", "Centro de mando", "Centre de commande", "مركز القيادة"),
            ["Compact grid"] = ("Compact grid", "شبکه فشرده", "Kompaktes Raster", "Cuadrícula compacta", "Grille compacte", "شبكة مضغوطة"),
            ["Compare collections"] = ("Compare collections", "مقایسه مجموعه‌ها", "Sammlungen vergleichen", "Comparar colecciones", "Comparer les collections", "مقارنة المجموعات"),
            ["Compare selected"] = ("Compare selected", "مقایسه موارد انتخاب‌شده", "Auswahl vergleichen", "Comparar selección", "Comparer la sélection", "مقارنة المحدد"),
            ["Comparison note"] = ("Comparison note", "یادداشت مقایسه", "Vergleichsnotiz", "Nota de comparación", "Note de comparaison", "ملاحظة المقارنة"),
            ["Continue watching"] = ("Continue watching", "ادامه تماشا", "Weiter ansehen", "Seguir viendo", "Continuer le visionnage", "متابعة المشاهدة"),
            ["Control the appearance, library paths, metadata providers and backups"] = ("Control the appearance, library paths, metadata providers and backups", "مدیریت ظاهر، مسیر کتابخانه، منابع اطلاعات و پشتیبان‌ها", "Darstellung, Bibliothekspfade, Metadatenanbieter und Sicherungen verwalten", "Controlar apariencia, rutas de biblioteca, proveedores de metadatos y copias", "Gérer l’apparence, les chemins de bibliothèque, les fournisseurs de métadonnées et les sauvegardes", "التحكم في المظهر ومسارات المكتبة ومصادر البيانات والنسخ الاحتياطية"),
            ["Create full backup"] = ("Create full backup", "ایجاد پشتیبان کامل", "Vollständige Sicherung erstellen", "Crear copia completa", "Créer une sauvegarde complète", "إنشاء نسخة احتياطية كاملة"),
            ["Create encrypted backup"] = ("Create encrypted backup", "ایجاد پشتیبان رمزگذاری‌شده", "Verschlüsselte Sicherung erstellen", "Crear copia cifrada", "Créer une sauvegarde chiffrée", "إنشاء نسخة احتياطية مشفرة"),
            ["Create safety backup before restore"] = ("Create safety backup before restore", "ایجاد پشتیبان ایمنی پیش از بازیابی", "Sicherheitssicherung vor Wiederherstellung erstellen", "Crear copia de seguridad antes de restaurar", "Créer une sauvegarde de sécurité avant restauration", "إنشاء نسخة أمان قبل الاستعادة"),
            ["Create read-only API token"] = ("Create read-only API token", "ایجاد توکن API فقط‌خواندنی", "Schreibgeschütztes API-Token erstellen", "Crear token API de solo lectura", "Créer un jeton API en lecture seule", "إنشاء رمز API للقراءة فقط"),
            ["Daily health reports"] = ("Daily health reports", "گزارش‌های روزانه سلامت", "Tägliche Zustandsberichte", "Informes diarios de estado", "Rapports d’état quotidiens", "تقارير الحالة اليومية"),
            ["Data directory"] = ("Data directory", "پوشه داده‌ها", "Datenverzeichnis", "Directorio de datos", "Répertoire de données", "مجلد البيانات"),
            ["Delete image"] = ("Delete image", "حذف تصویر", "Bild löschen", "Eliminar imagen", "Supprimer l’image", "حذف الصورة"),
            ["Delete profile"] = ("Delete profile", "حذف پروفایل", "Profil löschen", "Eliminar perfil", "Supprimer le profil", "حذف الملف الشخصي"),
            ["Destination root"] = ("Destination root", "مسیر ریشه مقصد", "Ziel-Stammverzeichnis", "Directorio raíz de destino", "Répertoire racine de destination", "المجلد الجذر للوجهة"),
            ["Detect editions"] = ("Detect editions", "تشخیص نسخه‌ها", "Ausgaben erkennen", "Detectar ediciones", "Détecter les éditions", "اكتشاف الإصدارات"),
            ["Device type"] = ("Device type", "نوع دستگاه", "Gerätetyp", "Tipo de dispositivo", "Type d’appareil", "نوع الجهاز"),
            ["Discover files"] = ("Discover files", "کشف فایل‌ها", "Dateien finden", "Descubrir archivos", "Découvrir les fichiers", "اكتشاف الملفات"),
            ["Download selected"] = ("Download selected", "دریافت موارد انتخاب‌شده", "Auswahl herunterladen", "Descargar selección", "Télécharger la sélection", "تنزيل المحدد"),
            ["Drive inventory & offline catalog"] = ("Drive inventory & offline catalog", "فهرست درایوها و کاتالوگ آفلاین", "Laufwerksinventar und Offline-Katalog", "Inventario de unidades y catálogo sin conexión", "Inventaire des lecteurs et catalogue hors ligne", "جرد الأقراص والفهرس دون اتصال"),
            ["Duplicate analysis has not been run."] = ("Duplicate analysis has not been run.", "تحلیل موارد تکراری هنوز اجرا نشده است.", "Die Duplikatanalyse wurde noch nicht ausgeführt.", "El análisis de duplicados aún no se ha ejecutado.", "L’analyse des doublons n’a pas encore été exécutée.", "لم يتم تشغيل تحليل العناصر المكررة بعد."),
            ["Edit subtitle"] = ("Edit subtitle", "ویرایش زیرنویس", "Untertitel bearbeiten", "Editar subtítulo", "Modifier le sous-titre", "تحرير الترجمة"),
            ["Empty file"] = ("Empty file", "فایل خالی", "Leere Datei", "Archivo vacío", "Fichier vide", "ملف فارغ"),
            ["Enable local AI features"] = ("Enable local AI features", "فعال‌سازی قابلیت‌های هوش مصنوعی محلی", "Lokale KI-Funktionen aktivieren", "Activar funciones de IA local", "Activer les fonctions d’IA locales", "تفعيل ميزات الذكاء الاصطناعي المحلي"),
            ["Find exact duplicates"] = ("Find exact duplicates", "یافتن موارد تکراری دقیق", "Exakte Duplikate finden", "Buscar duplicados exactos", "Rechercher les doublons exacts", "العثور على النسخ المطابقة تماماً"),
            ["Full backup"] = ("Full backup", "پشتیبان کامل", "Vollständige Sicherung", "Copia completa", "Sauvegarde complète", "نسخة احتياطية كاملة"),
            ["Image gallery"] = ("Image gallery", "گالری تصاویر", "Bildergalerie", "Galería de imágenes", "Galerie d’images", "معرض الصور"),
            ["Loading…"] = ("Loading…", "در حال بارگذاری…", "Wird geladen…", "Cargando…", "Chargement…", "جارٍ التحميل…"),
            ["No overview has been added yet."] = ("No overview has been added yet.", "هنوز خلاصه‌ای اضافه نشده است.", "Es wurde noch keine Übersicht hinzugefügt.", "Aún no se ha añadido una sinopsis.", "Aucun synopsis n’a encore été ajouté.", "لم تتم إضافة ملخص بعد."),
            ["No personal notes."] = ("No personal notes.", "یادداشت شخصی وجود ندارد.", "Keine persönlichen Notizen.", "No hay notas personales.", "Aucune note personnelle.", "لا توجد ملاحظات شخصية."),
            ["Open folder"] = ("Open folder", "باز کردن پوشه", "Ordner öffnen", "Abrir carpeta", "Ouvrir le dossier", "فتح المجلد"),
            ["Picture in Picture"] = ("Picture in Picture", "تصویر در تصویر", "Bild-in-Bild", "Imagen en imagen", "Image dans l’image", "صورة داخل صورة"),
            ["Play next now"] = ("Play next now", "پخش قسمت بعدی", "Nächste Folge jetzt abspielen", "Reproducir siguiente ahora", "Lire le suivant maintenant", "تشغيل التالي الآن"),
            ["Search scene images"] = ("Search scene images", "جست‌وجوی تصاویر صحنه", "Szenenbilder suchen", "Buscar imágenes de escenas", "Rechercher des images de scènes", "البحث عن صور المشاهد"),
            ["Select all"] = ("Select all", "انتخاب همه", "Alles auswählen", "Seleccionar todo", "Tout sélectionner", "تحديد الكل"),
            ["Stop monitoring"] = ("Stop monitoring", "توقف پایش", "Überwachung stoppen", "Detener supervisión", "Arrêter la surveillance", "إيقاف المراقبة"),
            ["Watch history"] = ("Watch history", "تاریخچه تماشا", "Wiedergabeverlauf", "Historial de visionado", "Historique de visionnage", "سجل المشاهدة"),
            ["Watch trailer"] = ("Watch trailer", "تماشای تریلر", "Trailer ansehen", "Ver tráiler", "Voir la bande-annonce", "مشاهدة الإعلان"),
            ["Paste a YouTube URL or direct MP4/WebM URL"] = ("Paste a YouTube URL or direct MP4/WebM URL", "پیوند YouTube یا نشانی مستقیم MP4/WebM را وارد کنید", "YouTube-URL oder direkte MP4-/WebM-URL einfügen", "Pega una URL de YouTube o una URL directa MP4/WebM", "Collez une URL YouTube ou une URL MP4/WebM directe", "الصق رابط YouTube أو رابط MP4/WebM مباشر"),
            ["Search YouTube for the official trailer, or paste a video URL above."] = ("Search YouTube for the official trailer, or paste a video URL above.", "تریلر رسمی را در YouTube جست‌وجو کنید یا نشانی ویدئو را در بالا وارد کنید.", "Suchen Sie auf YouTube nach dem offiziellen Trailer oder fügen Sie oben eine Video-URL ein.", "Busca el tráiler oficial en YouTube o pega arriba una URL de vídeo.", "Recherchez la bande-annonce officielle sur YouTube ou collez une URL vidéo ci-dessus.", "ابحث عن الإعلان الرسمي على YouTube أو الصق رابط الفيديو أعلاه."),
            ["YouTube search opened. Select the official trailer, or paste a direct video URL."] = ("YouTube search opened. Select the official trailer, or paste a direct video URL.", "جست‌وجوی YouTube باز شد. تریلر رسمی را انتخاب کنید یا نشانی مستقیم ویدئو را وارد کنید.", "Die YouTube-Suche wurde geöffnet. Wählen Sie den offiziellen Trailer oder fügen Sie eine direkte Video-URL ein.", "Se abrió la búsqueda de YouTube. Selecciona el tráiler oficial o pega una URL directa.", "La recherche YouTube est ouverte. Sélectionnez la bande-annonce officielle ou collez une URL directe.", "تم فتح بحث YouTube. اختر الإعلان الرسمي أو الصق رابط فيديو مباشر."),
            ["Only YouTube and direct HTTP(S) video URLs are allowed."] = ("Only YouTube and direct HTTP(S) video URLs are allowed.", "فقط پیوندهای YouTube و نشانی‌های مستقیم ویدئویی HTTP(S) مجاز هستند.", "Nur YouTube-Links und direkte HTTP(S)-Video-URLs sind zulässig.", "Solo se permiten enlaces de YouTube y URL directas de vídeo HTTP(S).", "Seuls les liens YouTube et les URL vidéo HTTP(S) directes sont autorisés.", "يُسمح فقط بروابط YouTube وروابط الفيديو المباشرة عبر HTTP(S)."),
            ["Enter a valid HTTPS YouTube link or direct HTTP(S) video URL."] = ("Enter a valid HTTPS YouTube link or direct HTTP(S) video URL.", "یک پیوند معتبر HTTPS از YouTube یا نشانی مستقیم ویدئویی HTTP(S) وارد کنید.", "Geben Sie einen gültigen HTTPS-YouTube-Link oder eine direkte HTTP(S)-Video-URL ein.", "Introduce un enlace HTTPS válido de YouTube o una URL directa de vídeo HTTP(S).", "Saisissez un lien HTTPS YouTube valide ou une URL vidéo HTTP(S) directe.", "أدخل رابط YouTube صالحاً عبر HTTPS أو رابط فيديو مباشر عبر HTTP(S)."),
            ["Find scenes by image"] = ("Find scenes by image", "یافتن صحنه‌ها با تصویر", "Szenen anhand eines Bildes finden", "Buscar escenas por imagen", "Rechercher des scènes par image", "العثور على المشاهد باستخدام صورة"),
            ["Extracts periodic thumbnails with FFmpeg and ranks them by visual similarity. This is local perceptual matching, not AI object recognition."] = ("Extracts periodic thumbnails with FFmpeg and ranks them by visual similarity. This is local perceptual matching, not AI object recognition.", "با FFmpeg در بازه‌های زمانی تصویر استخراج می‌کند و آن‌ها را براساس شباهت بصری رتبه‌بندی می‌کند. این تطبیق ادراکی محلی است، نه تشخیص اشیاء با هوش مصنوعی.", "Extrahiert mit FFmpeg regelmäßig Vorschaubilder und ordnet sie nach visueller Ähnlichkeit. Dies ist lokaler Wahrnehmungsvergleich, keine KI-Objekterkennung.", "Extrae miniaturas periódicas con FFmpeg y las clasifica por similitud visual. Es una comparación perceptual local, no reconocimiento de objetos por IA.", "Extrait des vignettes périodiques avec FFmpeg et les classe selon leur similarité visuelle. Il s’agit d’une comparaison perceptuelle locale, pas d’une reconnaissance d’objets par IA.", "يستخرج صوراً مصغرة دورية باستخدام FFmpeg ويرتبها حسب التشابه البصري. هذه مطابقة إدراكية محلية وليست تعرفاً على الأشياء بالذكاء الاصطناعي."),
            ["FFmpeg path"] = ("FFmpeg path", "مسیر FFmpeg", "FFmpeg-Pfad", "Ruta de FFmpeg", "Chemin FFmpeg", "مسار FFmpeg"),
            ["Sample interval (sec)"] = ("Sample interval (sec)", "فاصله نمونه‌برداری (ثانیه)", "Abtastintervall (Sek.)", "Intervalo de muestreo (s)", "Intervalle d’échantillonnage (s)", "الفاصل الزمني للعينة (ثانية)"),
            ["Index & search"] = ("Index & search", "نمایه‌سازی و جست‌وجو", "Indizieren und suchen", "Indexar y buscar", "Indexer et rechercher", "فهرسة وبحث"),
            ["Choose a video and a reference image to start."] = ("Choose a video and a reference image to start.", "برای شروع یک ویدئو و تصویر مرجع انتخاب کنید.", "Wählen Sie ein Video und ein Referenzbild aus, um zu beginnen.", "Elige un vídeo y una imagen de referencia para empezar.", "Choisissez une vidéo et une image de référence pour commencer.", "اختر فيديو وصورة مرجعية للبدء."),
            ["Sample interval must be between 3 and 600 seconds."] = ("Sample interval must be between 3 and 600 seconds.", "فاصله نمونه‌برداری باید بین ۳ تا ۶۰۰ ثانیه باشد.", "Das Abtastintervall muss zwischen 3 und 600 Sekunden liegen.", "El intervalo de muestreo debe estar entre 3 y 600 segundos.", "L’intervalle d’échantillonnage doit être compris entre 3 et 600 secondes.", "يجب أن يكون الفاصل الزمني للعينة بين 3 و600 ثانية."),
            ["Extracting frames and comparing visual fingerprints…"] = ("Extracting frames and comparing visual fingerprints…", "در حال استخراج فریم‌ها و مقایسه اثرانگشت‌های بصری…", "Frames werden extrahiert und visuelle Fingerabdrücke verglichen…", "Extrayendo fotogramas y comparando huellas visuales…", "Extraction des images et comparaison des empreintes visuelles…", "جارٍ استخراج الإطارات ومقارنة البصمات المرئية…"),
            ["No frames were extracted."] = ("No frames were extracted.", "هیچ فریمی استخراج نشد.", "Es wurden keine Frames extrahiert.", "No se extrajeron fotogramas.", "Aucune image n’a été extraite.", "لم يتم استخراج أي إطارات."),
            ["Search cancelled."] = ("Search cancelled.", "جست‌وجو لغو شد.", "Suche abgebrochen.", "Búsqueda cancelada.", "Recherche annulée.", "تم إلغاء البحث."),
            ["Similarity"] = ("Similarity", "شباهت", "Ähnlichkeit", "Similitud", "Similarité", "التشابه"),
            ["Position"] = ("Position", "موقعیت", "Position", "Posición", "Position", "الموضع"),
                ["YOUR PRIVATE SCREENING ROOM"] = ("YOUR PRIVATE SCREENING ROOM", "سالن نمایش خصوصی شما", "IHR PRIVATER VORFÜHRRAUM", "TU SALA DE CINE PRIVADA", "VOTRE SALLE DE CINÉMA PRIVÉE", "غرفة العرض الخاصة بك"),
            ["Cinema, curated around you."] = ("Cinema, curated around you.", "سینما، متناسب با سلیقه شما.", "Kino, auf Sie zugeschnitten.", "Cine, seleccionado para ti.", "Le cinéma, pensé pour vous.", "السينما، منتقاة وفق ذوقك."),
            ["Your library · your discoveries · your next favourite film"] = ("Your library · your discoveries · your next favourite film", "کتابخانه شما · کشف‌های شما · فیلم محبوب بعدی شما", "Ihre Bibliothek · Ihre Entdeckungen · Ihr nächster Lieblingsfilm", "Tu biblioteca · tus descubrimientos · tu próxima película favorita", "Votre bibliothèque · vos découvertes · votre prochain film préféré", "مكتبتك · اكتشافاتك · فيلمك المفضل التالي"),
            ["✦  Refresh experience"] = ("✦  Refresh experience", "✦  تازه‌سازی داشبورد", "✦  Ansicht aktualisieren", "✦  Actualizar panel", "✦  Actualiser le tableau de bord", "✦  تحديث لوحة التحكم"),
            ["COLLECTION"] = ("COLLECTION", "مجموعه", "SAMMLUNG", "COLECCIÓN", "COLLECTION", "المجموعة"),
            ["SERIES & EPISODES"] = ("SERIES & EPISODES", "سریال‌ها و قسمت‌ها", "SERIEN & FOLGEN", "SERIES Y EPISODIOS", "SÉRIES ET ÉPISODES", "المسلسلات والحلقات"),
            ["YOUR WATCH TIME"] = ("YOUR WATCH TIME", "زمان تماشای شما", "IHRE SEHZEIT", "TU TIEMPO DE VISUALIZACIÓN", "VOTRE TEMPS DE VISIONNAGE", "وقت المشاهدة"),
            ["AVAILABLE STORAGE"] = ("AVAILABLE STORAGE", "فضای ذخیره‌سازی آزاد", "VERFÜGBARER SPEICHER", "ALMACENAMIENTO DISPONIBLE", "STOCKAGE DISPONIBLE", "مساحة التخزين المتاحة"),
            ["Storage & library health"] = ("Storage & library health", "سلامت فضای ذخیره‌سازی و کتابخانه", "Speicher- und Bibliotheksstatus", "Estado del almacenamiento y la biblioteca", "État du stockage et de la bibliothèque", "حالة التخزين والمكتبة"),
            ["Manage storage  →"] = ("Manage storage  →", "مدیریت فضای ذخیره‌سازی ←", "Speicher verwalten →", "Gestionar almacenamiento →", "Gérer le stockage →", "إدارة التخزين ←"),
            ["Library attention"] = ("Library attention", "موارد نیازمند بررسی در آرشیو", "Bibliothek benötigt Aufmerksamkeit", "Atención de la biblioteca", "Points à vérifier dans la bibliothèque", "عناصر المكتبة التي تتطلب الانتباه"),
            ["Review  →"] = ("Review  →", "بررسی ←", "Prüfen →", "Revisar →", "Examiner →", "مراجعة ←"),
            ["Coming up · next 7 days"] = ("Coming up · next 7 days", "پیش رو · ۷ روز آینده", "Demnächst · nächste 7 Tage", "Próximamente · próximos 7 días", "À venir · 7 prochains jours", "القادم · الأيام السبعة التالية"),
            ["Series calendar  →"] = ("Series calendar  →", "تقویم سریال‌ها ←", "Serienkalender →", "Calendario de series →", "Calendrier des séries →", "تقويم المسلسلات ←"),
            ["Your cinema shortcuts"] = ("Your cinema shortcuts", "دسترسی سریع سینمای شما", "Ihre Kino-Schnellzugriffe", "Accesos rápidos de cine", "Raccourcis de votre cinéma", "اختصارات السينما الخاصة بك"),
            ["PERSONAL VIEWING"] = ("PERSONAL VIEWING", "تماشای شخصی", "PERSÖNLICHES SEHEN", "VISIONADO PERSONAL", "VISIONNAGE PERSONNEL", "المشاهدة الشخصية"),
            ["LIBRARY CONTROL CENTER"] = ("LIBRARY CONTROL CENTER", "مرکز کنترل کتابخانه", "BIBLIOTHEKS-KONTROLLZENTRUM", "CENTRO DE CONTROL DE BIBLIOTECA", "CENTRE DE CONTRÔLE DE LA BIBLIOTHÈQUE", "مركز التحكم بالمكتبة"),
            ["Your collection, under control."] = ("Your collection, under control.", "مجموعه شما، همیشه تحت کنترل.", "Ihre Sammlung – stets im Griff.", "Tu colección, siempre bajo control.", "Votre collection, toujours maîtrisée.", "مجموعتك تحت السيطرة دائماً."),
            ["Manage folders, monitor changes and inspect media health without touching your original files."] = ("Manage folders, monitor changes and inspect media health without touching your original files.", "پوشه‌ها را مدیریت کنید، تغییرات را زیر نظر بگیرید و سلامت رسانه را بدون دست‌کاری فایل‌های اصلی بررسی کنید.", "Verwalten Sie Ordner, überwachen Sie Änderungen und prüfen Sie den Medienstatus, ohne Originaldateien anzutasten.", "Gestiona carpetas, supervisa cambios y revisa el estado de los medios sin modificar los archivos originales.", "Gérez les dossiers, surveillez les changements et vérifiez l’état des médias sans toucher aux fichiers originaux.", "أدر المجلدات وراقب التغييرات وافحص سلامة الوسائط دون المساس بالملفات الأصلية."),
            ["SMART LIBRARY"] = ("SMART LIBRARY", "کتابخانه هوشمند", "INTELLIGENTE BIBLIOTHEK", "BIBLIOTECA INTELIGENTE", "BIBLIOTHÈQUE INTELLIGENTE", "المكتبة الذكية"),
            ["＋ Add folder"] = ("＋ Add folder", "＋ افزودن پوشه", "＋ Ordner hinzufügen", "＋ Añadir carpeta", "＋ Ajouter un dossier", "＋ إضافة مجلد"),
            ["▶ Scan now"] = ("▶ Scan now", "▶ اسکن اکنون", "▶ Jetzt scannen", "▶ Escanear ahora", "▶ Analyser maintenant", "▶ فحص الآن"),
            ["LATEST SCAN SNAPSHOT"] = ("LATEST SCAN SNAPSHOT", "خلاصه آخرین اسکن", "LETZTER SCAN-ÜBERBLICK", "RESUMEN DEL ÚLTIMO ESCANEO", "RÉSUMÉ DU DERNIER SCAN", "ملخص آخر فحص"),
            ["FOUND"] = ("FOUND", "پیدا شده", "GEFUNDEN", "ENCONTRADOS", "TROUVÉS", "تم العثور عليها"),
            ["NEW"] = ("NEW", "جدید", "NEU", "NUEVOS", "NOUVEAUX", "جديد"),
            ["MISSING"] = ("MISSING", "گمشده", "FEHLT", "FALTANTES", "MANQUANTS", "مفقود"),
            ["DUPLICATE GROUPS"] = ("DUPLICATE GROUPS", "گروه‌های تکراری", "DUPLIKATGRUPPEN", "GRUPOS DUPLICADOS", "GROUPES EN DOUBLE", "مجموعات مكررة"),
            ["SCAN REPORT"] = ("SCAN REPORT", "گزارش اسکن", "SCANBERICHT", "INFORME DE ESCANEO", "RAPPORT D’ANALYSE", "تقرير الفحص"),
            ["Review new, missing and duplicate media entries"] = ("Review new, missing and duplicate media entries", "موارد جدید، گمشده و تکراری رسانه را بررسی کنید", "Prüfen Sie neue, fehlende und doppelte Medieneinträge", "Revisa medios nuevos, faltantes y duplicados", "Vérifiez les médias nouveaux, manquants et en double", "راجع عناصر الوسائط الجديدة والمفقودة والمكررة"),
            ["Read-only report · no files are deleted"] = ("Read-only report · no files are deleted", "گزارش فقط‌خواندنی · هیچ فایلی حذف نمی‌شود", "Schreibgeschützter Bericht · keine Dateien werden gelöscht", "Informe de solo lectura · no se elimina ningún archivo", "Rapport en lecture seule · aucun fichier n’est supprimé", "تقرير للقراءة فقط · لا يتم حذف أي ملفات"),
            ["↻ Refresh folders"] = ("↻ Refresh folders", "↻ تازه‌سازی پوشه‌ها", "↻ Ordner aktualisieren", "↻ Actualizar carpetas", "↻ Actualiser les dossiers", "↻ تحديث المجلدات"),
            ["YOUR MOVIE COLLECTION"] = ("YOUR MOVIE COLLECTION", "مجموعه فیلم‌های شما", "IHRE FILMSAMMLUNG", "TU COLECCIÓN DE PELÍCULAS", "VOTRE COLLECTION DE FILMS", "مجموعة أفلامك"),
            ["The library, beautifully organised."] = ("The library, beautifully organised.", "کتابخانه‌ای زیبا و منظم.", "Die Bibliothek – stilvoll organisiert.", "La biblioteca, organizada con estilo.", "La bibliothèque, élégamment organisée.", "مكتبتك، منظمة بأناقة."),
            ["Explore your films, revisit favourites and keep your watchlist moving."] = ("Explore your films, revisit favourites and keep your watchlist moving.", "فیلم‌ها را مرور کنید، به آثار محبوب برگردید و فهرست تماشای خود را به‌روز نگه دارید.", "Entdecken Sie Filme, sehen Sie Favoriten erneut und halten Sie Ihre Merkliste aktuell.", "Explora películas, vuelve a tus favoritas y mantén activa tu lista.", "Explorez vos films, retrouvez vos favoris et gardez votre liste à jour.", "استكشف أفلامك وعد إلى مفضلاتك وحافظ على تحديث قائمة المشاهدة."),
            ["PERSONAL CINEMA"] = ("PERSONAL CINEMA", "سینمای شخصی", "PERSÖNLICHES KINO", "CINE PERSONAL", "CINÉMA PERSONNEL", "السينما الشخصية"),
            ["▶ Play"] = ("▶ Play", "▶ پخش", "▶ Abspielen", "▶ Reproducir", "▶ Lire", "▶ تشغيل"),
            ["✓ Watched"] = ("✓ Watched", "✓ تماشا شده", "✓ Gesehen", "✓ Vista", "✓ Vu", "✓ تمت المشاهدة"),
            ["Unwatched"] = ("Unwatched", "تماشا نشده", "Nicht gesehen", "No vista", "Non vu", "لم تتم المشاهدة"),
            ["Compare"] = ("Compare", "مقایسه", "Vergleichen", "Comparar", "Comparer", "مقارنة"),
            ["＋ Add movie"] = ("＋ Add movie", "＋ افزودن فیلم", "＋ Film hinzufügen", "＋ Añadir película", "＋ Ajouter un film", "＋ إضافة فيلم"),
            ["Arctic Silver"] = ("Arctic Silver", "نقره‌ای قطبی", "Arktisches Silber", "Plata ártica", "Argent arctique", "فضي قطبي"),
            ["Amethyst Velvet"] = ("Amethyst Velvet", "مخمل آمتیست", "Amethyst-Samt", "Terciopelo amatista", "Velours améthyste", "مخمل الجمشت"),
            ["Sakura Blush"] = ("Sakura Blush", "شکوفه ساکورا", "Sakura-Rosa", "Rosa Sakura", "Rose Sakura", "وردي ساكورا"),
            ["Forest Emerald"] = ("Forest Emerald", "زمرد جنگلی", "Waldsmaragd", "Esmeralda del bosque", "Émeraude forestière", "زمرد الغابة"),
            ["Copper Lounge"] = ("Copper Lounge", "لانژ مسی", "Kupfer-Lounge", "Salón cobrizo", "Salon cuivré", "صالة النحاس"),
            ["Monochrome Studio"] = ("Monochrome Studio", "استودیوی تک‌رنگ", "Monochrom-Studio", "Estudio monocromo", "Studio monochrome", "استوديو أحادي اللون"),
            ["Cyber Cyan"] = ("Cyber Cyan", "فیروزه‌ای سایبری", "Cyber-Cyan", "Cian cibernético", "Cyan cyber", "سماوي إلكتروني"),
            ["Burgundy Velvet"] = ("Burgundy Velvet", "مخمل زرشکی", "Burgunder-Samt", "Terciopelo burdeos", "Velours bordeaux", "مخمل خمري"),
            ["Desert Dusk"] = ("Desert Dusk", "غروب کویر", "Wüstendämmerung", "Atardecer del desierto", "Crépuscule du désert", "غروب الصحراء"),
            ["Aurora Borealis"] = ("Aurora Borealis", "شفق قطبی", "Polarlicht", "Aurora boreal", "Aurore boréale", "الشفق القطبي"),
        };

    private sealed record LanguageFile(string Culture, string Direction, Dictionary<string, string> Translations);
    private static readonly IReadOnlyDictionary<string, LanguageFile> LanguageFiles = LoadLanguageFiles();

    private static IReadOnlyDictionary<string, LanguageFile> LoadLanguageFiles()
    {
        var result = new Dictionary<string, LanguageFile>(StringComparer.OrdinalIgnoreCase);
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var resource in assembly.GetManifestResourceNames().Where(x => x.Contains(".Resources.Languages.", StringComparison.Ordinal) && x.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            var code = resource.Split(".Resources.Languages.", StringSplitOptions.None).Last()[..^5];
            using var stream = assembly.GetManifestResourceStream(resource);
            if (stream is null) continue;
            try
            {
                using var document = JsonDocument.Parse(stream);
                var root = document.RootElement;
                var culture = root.TryGetProperty("culture", out var cultureNode) ? cultureNode.GetString() : null;
                var direction = root.TryGetProperty("direction", out var directionNode) ? directionNode.GetString() : "ltr";
                var translations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (root.TryGetProperty("translations", out var translationsNode) && translationsNode.ValueKind == JsonValueKind.Object)
                    foreach (var property in translationsNode.EnumerateObject())
                        if (property.Value.ValueKind == JsonValueKind.String)
                            translations[property.Name] = property.Value.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(culture))
                    result[code] = new LanguageFile(culture, direction ?? "ltr", translations);
            }
            catch (JsonException) { /* Invalid optional language packs are ignored safely. */ }
        }
        return result;
    }

    public static LocalizationService Current { get; } = new();
    private string _language = "fa";
    public string Language => _language;
    public CultureInfo Culture => CultureInfo.GetCultureInfo(LanguageFiles.TryGetValue(_language, out var languageFile) ? languageFile.Culture : _language);
    public IReadOnlyList<string> SupportedLanguages => LanguageFiles.Keys
        .Concat(new[] { "fa", "en", "de", "es", "fr", "ar" })
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
    public FlowDirection Direction => LanguageFiles.TryGetValue(_language, out var languageFile)
        ? (string.Equals(languageFile.Direction, "rtl", StringComparison.OrdinalIgnoreCase) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight)
        : _language is "fa" or "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public string this[string key] => LanguageFiles.TryGetValue(_language, out var languageFile) && languageFile.Translations.TryGetValue(key, out var translated)
        ? translated
        : Catalog.TryGetValue(key, out var value)
            ? _language switch { "fa" => value.Fa, "de" => value.De, "es" => value.Es, "fr" => value.Fr, "ar" => value.Ar, _ => value.En }
            : key;

    /// <summary>Resolve a known localized label back to its canonical English source.</summary>
    public bool TryGetSourceText(string? candidate, out string source)
    {
        source = candidate ?? string.Empty;
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        foreach (var entry in Catalog.Values)
        {
            if (new[] { entry.En, entry.Fa, entry.De, entry.Es, entry.Fr, entry.Ar }
                .Any(x => string.Equals(x, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                source = entry.En;
                return true;
            }
        }
        foreach (var file in LanguageFiles.Values)
        {
            // A source key is valid even when the active language pack has no entry yet.
            // This lets the runtime localization watcher recognize code-behind literals
            // and attempt the shared catalog/token fallback instead of silently ignoring them.
            if (file.Translations.ContainsKey(candidate))
            {
                source = Catalog.TryGetValue(candidate, out var sourceEntry) ? sourceEntry.En : candidate;
                return true;
            }

            var match = file.Translations.FirstOrDefault(x => string.Equals(x.Value, candidate, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(match.Key) && (match.Key.Contains(' ') || Catalog.ContainsKey(match.Key)))
            {
                source = Catalog.TryGetValue(match.Key, out var catalogEntry) ? catalogEntry.En : match.Key;
                return true;
            }
        }
        return false;
    }

    private string TranslateFragment(string fragment)
    {
        var value = Regex.Replace(fragment.Trim(), @"^(?:a|an|the|this|that|selected|available|existing)\s+", string.Empty, RegexOptions.IgnoreCase);
        return Regex.Replace(value, @"[\p{L}\p{M}]+(?:[-'][\p{L}\p{M}]+)*", match =>
        {
            if (LanguageFiles.TryGetValue(_language, out var file) && file.Translations.TryGetValue(match.Value, out var translated))
                return translated;
            var term = Catalog.Values.FirstOrDefault(x =>
                string.Equals(x.En, match.Value, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.Fa, match.Value, StringComparison.Ordinal) ||
                string.Equals(x.Ar, match.Value, StringComparison.Ordinal));
            return term == default ? match.Value : Pick(term);
        });
    }

    /// <summary>Translate common validation and selection messages with language-specific sentence structure.</summary>
    private string? TranslateCommonMessage(string value)
    {
        var lang = _language;
        Match m;
        if ((m = Regex.Match(value, @"^Select (.+) first\.$", RegexOptions.IgnoreCase)).Success)
        {
            var item = TranslateFragment(m.Groups[1].Value);
            return lang switch
            {
                "fa" => $"ابتدا {item} را انتخاب کنید.", "de" => $"Wählen Sie zuerst {item} aus.",
                "es" => $"Selecciona primero {item}.", "fr" => $"Sélectionnez d’abord {item}.",
                "ar" => $"يرجى تحديد {item} أولاً.", _ => value
            };
        }
        if ((m = Regex.Match(value, @"^Select (.+)\.$", RegexOptions.IgnoreCase)).Success)
        {
            var item = TranslateFragment(m.Groups[1].Value);
            return lang switch
            {
                "fa" => $"{item} را انتخاب کنید.", "de" => $"Wählen Sie {item} aus.",
                "es" => $"Selecciona {item}.", "fr" => $"Sélectionnez {item}.",
                "ar" => $"حدد {item}.", _ => value
            };
        }
        if ((m = Regex.Match(value, @"^Refresh (.+) first\.$", RegexOptions.IgnoreCase)).Success)
        {
            var item = TranslateFragment(m.Groups[1].Value);
            return lang switch
            {
                "fa" => $"ابتدا {item} را به‌روزرسانی کنید.", "de" => $"Aktualisieren Sie zuerst {item}.",
                "es" => $"Actualiza primero {item}.", "fr" => $"Actualisez d’abord {item}.",
                "ar" => $"حدّث {item} أولاً.", _ => value
            };
        }
        if ((m = Regex.Match(value, @"^Load (.+) first\.$", RegexOptions.IgnoreCase)).Success)
        {
            var item = TranslateFragment(m.Groups[1].Value);
            return lang switch
            {
                "fa" => $"ابتدا {item} را بارگذاری کنید.", "de" => $"Laden Sie zuerst {item}.",
                "es" => $"Carga primero {item}.", "fr" => $"Chargez d’abord {item}.",
                "ar" => $"حمّل {item} أولاً.", _ => value
            };
        }
        if ((m = Regex.Match(value, @"^Save or select (.+) first\.$", RegexOptions.IgnoreCase)).Success)
        {
            var item = TranslateFragment(m.Groups[1].Value);
            return lang switch
            {
                "fa" => $"ابتدا {item} را ذخیره یا انتخاب کنید.", "de" => $"Speichern oder wählen Sie zuerst {item} aus.",
                "es" => $"Guarda o selecciona primero {item}.", "fr" => $"Enregistrez ou sélectionnez d’abord {item}.",
                "ar" => $"احفظ أو حدد {item} أولاً.", _ => value
            };
        }
        if ((m = Regex.Match(value, @"^Enter (.+) first\.$", RegexOptions.IgnoreCase)).Success)
        {
            var item = TranslateFragment(m.Groups[1].Value);
            return lang switch
            {
                "fa" => $"ابتدا {item} را وارد کنید.", "de" => $"Geben Sie zuerst {item} ein.",
                "es" => $"Introduce primero {item}.", "fr" => $"Saisissez d’abord {item}.",
                "ar" => $"أدخل {item} أولاً.", _ => value
            };
        }
        if ((m = Regex.Match(value, @"^Run (.+) first\.$", RegexOptions.IgnoreCase)).Success)
        {
            var item = TranslateFragment(m.Groups[1].Value);
            return lang switch
            {
                "fa" => $"ابتدا {item} را اجرا کنید.", "de" => $"Führen Sie zuerst {item} aus.",
                "es" => $"Ejecuta primero {item}.", "fr" => $"Exécutez d’abord {item}.",
                "ar" => $"شغّل {item} أولاً.", _ => value
            };
        }
        if ((m = Regex.Match(value, @"^Enter a valid (.+)\.$", RegexOptions.IgnoreCase)).Success)
        {
            var item = TranslateFragment(m.Groups[1].Value);
            return lang switch
            {
                "fa" => $"یک {item} معتبر وارد کنید.", "de" => $"Geben Sie eine gültige {item} ein.",
                "es" => $"Introduce un/a {item} válido/a.", "fr" => $"Saisissez un(e) {item} valide.",
                "ar" => $"أدخل {item} صالحًا.", _ => value
            };
        }
        if ((m = Regex.Match(value, @"^(.+) is required\.$", RegexOptions.IgnoreCase)).Success)
        {
            var item = TranslateFragment(m.Groups[1].Value);
            return lang switch
            {
                "fa" => $"وارد کردن {item} الزامی است.", "de" => $"{item} ist erforderlich.",
                "es" => $"{item} es obligatorio.", "fr" => $"{item} est obligatoire.",
                "ar" => $"{item} مطلوب.", _ => value
            };
        }
        if ((m = Regex.Match(value, @"^Select at least one (.+)\.$", RegexOptions.IgnoreCase)).Success)
        {
            var item = TranslateFragment(m.Groups[1].Value);
            return lang switch
            {
                "fa" => $"حداقل یک {item} انتخاب کنید.", "de" => $"Wählen Sie mindestens {item} aus.",
                "es" => $"Selecciona al menos un/a {item}.", "fr" => $"Sélectionnez au moins un(e) {item}.",
                "ar" => $"حدد {item} واحدًا على الأقل.", _ => value
        };
        }
        return null;
    }

    /// <summary>Translate a literal UI label from the six-language catalog. Unknown text is preserved safely.</summary>
    public string TranslateText(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return source ?? string.Empty;
        var value = source.Trim();
        if (TryGetSourceText(value, out var canonicalSource)) value = canonicalSource;
        if (LanguageFiles.TryGetValue(_language, out var activeFile) && activeFile.Translations.TryGetValue(value, out var fileTranslation))
            return fileTranslation;

        // Match reviewed localized format strings such as "Average personal rating: {0}"
        // against their runtime values while preserving the formatted arguments.
        if (activeFile is not null)
        {
            foreach (var template in activeFile.Translations)
            {
                if (!template.Key.Contains("{0}", StringComparison.Ordinal)) continue;
                var pattern = Regex.Escape(template.Key);
                pattern = Regex.Replace(pattern, @"\\\{\d+\\\}", "(.+?)");
                var match = Regex.Match(value, "^" + pattern + "$");
                if (!match.Success) continue;
                var translatedTemplate = template.Value;
                for (var i = 1; i < match.Groups.Count; i++)
                {
                    var argument = match.Groups[i].Value;
                    if (activeFile.Translations.TryGetValue(argument, out var localizedArgument))
                        argument = localizedArgument;
                    translatedTemplate = translatedTemplate.Replace("{" + (i - 1) + "}", argument, StringComparison.Ordinal);
                }
                return translatedTemplate;
            }
        }
        foreach (var entry in Catalog.Values)
        {
            if (string.Equals(value, entry.En, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, entry.Fa, StringComparison.Ordinal) ||
                string.Equals(value, entry.De, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, entry.Es, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, entry.Fr, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, entry.Ar, StringComparison.Ordinal))
                return Pick(entry);
        }

        var patterned = TranslateCommonMessage(value);
        if (patterned is not null) return patterned;

        // Legacy screens contain bilingual captions. Keep the Persian half in Persian UI;
        // translate the English half for the other supported languages.
        var parts = value.Split(" / ", 2, StringSplitOptions.TrimEntries);
        var textToTranslate = value;
        if (parts.Length == 2)
        {
            static int PersianCharacters(string text) =>
                text.Count(ch => ch is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\u08A0' and <= '\u08FF');

            var firstPersian = PersianCharacters(parts[0]);
            var secondPersian = PersianCharacters(parts[1]);

            // Legacy XAML is inconsistent: some captions are "English / Persian",
            // others are "Persian / English". Always select by script, never by position.
            if (_language == "fa")
            {
                if (firstPersian > 0 || secondPersian > 0)
                    return firstPersian >= secondPersian ? parts[0] : parts[1];
            }
            else
            {
                if (firstPersian > 0 && secondPersian == 0) textToTranslate = parts[1];
                else if (secondPersian > 0 && firstPersian == 0) textToTranslate = parts[0];
                else textToTranslate = parts[0];
            }
        }

        // Compose translations for concise labels from the same reviewed term catalog.
        // Long instructions and tooltips are never machine-composed: they remain readable
        // until a reviewed full-sentence translation is added to the language pack.
        if (textToTranslate.Length > 72) return textToTranslate;
        // This covers common UI combinations (e.g. "Movie Library Health") while leaving
        // identifiers, codecs, provider names and unknown words unchanged.
        var words = Regex.Matches(textToTranslate, @"[\p{L}\p{M}]+(?:[-'][\p{L}\p{M}]+)*")
            .Cast<Match>().ToList();
        if (words.Count == 0) return textToTranslate;
        var recognized = 0;
        var translated = Regex.Replace(textToTranslate, @"[\p{L}\p{M}]+(?:[-'][\p{L}\p{M}]+)*", match =>
        {
            if (activeFile is not null && activeFile.Translations.TryGetValue(match.Value, out var wordTranslation))
            {
                recognized++;
                return wordTranslation;
            }
            var term = Catalog.Values.FirstOrDefault(x =>
                string.Equals(x.En, match.Value, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.Fa, match.Value, StringComparison.Ordinal) ||
                string.Equals(x.Ar, match.Value, StringComparison.Ordinal));
            if (term == default) return match.Value;
            recognized++;
            return Pick(term);
        });
        return recognized > 0 && recognized >= Math.Ceiling(words.Count * 0.45)
            ? translated : textToTranslate;
    }

    private string Pick((string En, string Fa, string De, string Es, string Fr, string Ar) entry) =>
        _language switch { "fa" => entry.Fa, "de" => entry.De, "es" => entry.Es, "fr" => entry.Fr, "ar" => entry.Ar, _ => entry.En };

    public void SetLanguage(string? language)
    {
        var normalized = (language ?? "en").Trim().ToLowerInvariant();
        normalized = normalized.Split('-', '_')[0];
        _language = SupportedLanguages.Contains(normalized, StringComparer.OrdinalIgnoreCase) ? normalized : "en";
        var culture = Culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        if (Application.Current is { } app)
        {
            app.Dispatcher.InvokeAsync(() =>
            {
                app.Resources["AppFlowDirection"] = Direction;
                app.Resources["AppCulture"] = culture;
            });
        }
        OnPropertyChanged(nameof(Language));
        OnPropertyChanged(nameof(Direction));
        OnPropertyChanged("Item[]");
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

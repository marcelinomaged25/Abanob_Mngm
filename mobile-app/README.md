# تطبيق موبايل — خورس القديس أبانوب

نسخة موبايل (Android) من الموقع بكل صفحاته ومميزاته **ما عدا شات الكنيسة** (أيقونة القديس أبانوب، صفحة `/ask-about-ritual`، وقاعدة المعرفة وتحليلات الشات في لوحة الخدام).

> المجلد ده مستقل تمامًا: نسخة من كود الواجهة جوه `mobile-app/src`، ومش بيعدّل أي حاجة في `react-app/` ولا في الـAPI ولا في إعدادات Vercel/Render. التطبيق بيكلم نفس الـAPI الحالي (`https://abanob-mngm.onrender.com`) ونفس قاعدة البيانات، يعني أي بيانات بتتسجل من الموقع بتظهر في التطبيق والعكس.

## المحتوى

- صفحة الأهالي (البحث عن الولد، الإشعارات، الحضور بالـQR، طلب متابعة).
- دوري أبانوب، حياة القديس أبانوب، القراءة اليومية + البانوراما، التعليم، الكتب، فيديوهات الكتاب المقدس، مواعيد القداسات.
- لوحة الخدام كاملة (`/admin`): الزيارات، الاتصالات، التقارير، الحضور، مسح QR بالكاميرا، طباعة كروت QR، إدارة الأسماء، التقييمات، الإشعارات، إدارة المحتوى، إدارة الأسئلة، تصدير Excel/CSV.

## اختلافات بسيطة عن الموقع (عشان يشتغل صح على الموبايل)

| الموقع | التطبيق |
| --- | --- |
| تنزيل ملفات Excel/CSV مباشرة | بيفتح قائمة المشاركة (حفظ في الملفات، واتساب، Drive...) |
| `window.print()` | بيفتح شاشة الطباعة في أندرويد (فيها «حفظ كـPDF») |
| رابط كود QR من عنوان الصفحة الحالية | دايمًا `https://abanob-mngm.vercel.app/qr/...` عشان الكروت المطبوعة تشتغل من أي موبايل |
| — | زرار الرجوع في أندرويد بيرجع للصفحة السابقة، ومن الرئيسية بيقفل التطبيق |

## البناء

المتطلبات: Node.js 22، JDK 21، Android SDK (platform 36).

```sh
cd mobile-app
npm install
npm run apk:debug          # APK للتجربة: android/app/build/outputs/apk/debug/app-debug.apk
npm run open:android       # فتح المشروع في Android Studio
```

متغيرات اختيارية وقت البناء (في `mobile-app/.env`):

```dotenv
VITE_API_URL=https://abanob-mngm.onrender.com
VITE_PUBLIC_SITE_URL=https://abanob-mngm.vercel.app
```

### نسخة للنشر على Google Play

1. اعمل keystore مرة واحدة واحتفظ بيه في مكان آمن (مستثنى من Git):
   `keytool -genkey -v -keystore abanoub-release.jks -alias abanoub -keyalg RSA -keysize 2048 -validity 10000`
2. افتح المشروع في Android Studio ← Build ← Generate Signed App Bundle، أو اضبط `signingConfigs` في `android/app/build.gradle`.
3. `npm run aab:release` يطلع `android/app/build/outputs/bundle/release/app-release.aab`.
4. زوّد `versionCode` و`versionName` في `android/app/build.gradle` مع كل إصدار.

### iOS

محتاج جهاز Mac عليه Xcode: `npm i @capacitor/ios@8 && npx cap add ios && npx cap open ios`، وضيف `NSCameraUsageDescription` في `Info.plist` عشان مسح الـQR.

## تحديث التطبيق بعد تعديل الموقع

الكود منسوخ، فأي تعديل جديد في `react-app/src` مش بيوصل للتطبيق تلقائيًا. انسخ الملف المعدَّل لـ`mobile-app/src` (من غير ملفات الشات) وراجع التعديلات الخاصة بالموبايل في `App.jsx` (`saveBlob` و`publicSiteUrl` وإزالة الشات)، وبعدين `npm run sync`.

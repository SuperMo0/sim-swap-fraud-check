"use strict";

const text = {
  en: {
    brand: "Mo Bank", demoBadge: "Demo", title: "Sign in to online banking",
    lead: "Use the mobile number you registered with us.", phone: "Mobile number", password: "Password", submit: "Sign in",
    note: "Before you sign in, we check with your mobile operator that your SIM card hasn't changed recently.",
    footer: "A demo of SIM swap fraud checks. Mo Bank is not a real bank, so don't enter real details.",
    pageTitle: "Sign in · Mo Bank",
    demoTitle: "Demo accounts", demo1: "no recent SIM change: signs in", demo2: "SIM swapped 2 hours ago: blocked",
    demo3: "SIM swapped 10 days ago: signs in", demoPassword: "Password for all:",
    welcome: "Welcome", logout: "Sign out", language: "العربية", checking: "Checking…",
    "invalid-credentials": "Phone number or password is wrong.",
    "sim-swap-detected": "Sign-in paused: this number's SIM changed in the last 24 hours. Call the number on your card or visit a branch to confirm it's you.",
    "sim-swap-unverifiable": "Sign-in paused: your mobile operator cannot confirm this number. Call the number on your card or visit a branch.",
    "sim-swap-check-unavailable": "We could not finish a security check. Please try again in a moment.",
    "too-many-sign-in-attempts": "Too many attempts. Wait a minute and try again.",
    invalid: "Enter your number in international format, like +99999990001, and your password.",
    error: "Something went wrong. Please try again.",
  },
  ar: {
    brand: "مو بنك", demoBadge: "تجريبي", title: "تسجيل الدخول إلى الخدمات المصرفية",
    lead: "استخدم رقم الجوال المسجّل لدينا.", phone: "رقم الجوال", password: "كلمة المرور", submit: "دخول",
    note: "قبل تسجيل دخولك، نتأكد من مشغّل الاتصالات أن شريحة جوالك لم تتغيّر مؤخراً.",
    footer: "عرض تجريبي لفحص احتيال تبديل الشريحة. مو بنك ليس بنكاً حقيقياً، فلا تُدخل بيانات حقيقية.",
    pageTitle: "تسجيل الدخول · مو بنك",
    demoTitle: "حسابات تجريبية", demo1: "لا تغيير حديث للشريحة: يدخل", demo2: "بُدّلت الشريحة قبل ساعتين: محظور",
    demo3: "بُدّلت الشريحة قبل 10 أيام: يدخل", demoPassword: "كلمة المرور للجميع:",
    welcome: "أهلاً بك", logout: "تسجيل الخروج", language: "English", checking: "جارٍ التحقق…",
    "invalid-credentials": "رقم الجوال أو كلمة المرور غير صحيحة.",
    "sim-swap-detected": "أوقفنا تسجيل الدخول مؤقتاً: تغيّرت شريحة هذا الرقم خلال آخر 24 ساعة. اتصل بالرقم المطبوع على بطاقتك أو زر أحد الفروع لتأكيد هويتك.",
    "sim-swap-unverifiable": "أوقفنا تسجيل الدخول مؤقتاً: لا يستطيع مشغّل الاتصالات تأكيد هذا الرقم. اتصل بالرقم المطبوع على بطاقتك أو زر أحد الفروع.",
    "sim-swap-check-unavailable": "تعذّر إكمال فحص أمني. حاول مرة أخرى بعد قليل.",
    "too-many-sign-in-attempts": "محاولات كثيرة. انتظر دقيقة ثم حاول مجدداً.",
    invalid: "أدخل رقمك بالصيغة الدولية مثل ‎+99999990001‎ وكلمة المرور.",
    error: "حدث خطأ. حاول مرة أخرى.",
  },
};

let language = "en";
const $ = (id) => document.getElementById(id);

function setLanguage(next) {
  language = next;
  document.documentElement.lang = next;
  document.documentElement.dir = next === "ar" ? "rtl" : "ltr";
  for (const element of document.querySelectorAll("[data-i18n]")) {
    element.textContent = text[next][element.dataset.i18n];
  }
  document.title = text[next].pageTitle;
  const toggle = $("language");
  toggle.textContent = text[next].language;
  toggle.lang = next === "ar" ? "en" : "ar";
}

function say(key, kind) {
  const message = $("message");
  message.textContent = text[language][key] ?? text[language].error;
  message.className = kind;
}

function showCustomer(customer) {
  $("customer-name").textContent = customer.displayName;
  $("customer-phone").textContent = customer.phoneNumber;
  $("sign-in").hidden = true;
  $("signed-in").hidden = false;
}

$("language").addEventListener("click", () => setLanguage(language === "en" ? "ar" : "en"));

$("login-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  if (!form.checkValidity()) {
    say("invalid", "warning");
    return;
  }

  $("submit").disabled = true;
  say("checking", "info");
  try {
    const response = await fetch("/api/v1/login", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ phoneNumber: form.phoneNumber.value.trim(), password: form.password.value }),
    });
    if (response.ok) {
      showCustomer(await response.json());
      return;
    }
    const problem = await response.json().catch(() => ({}));
    const slug = response.status === 400 ? "invalid" : (problem.type ?? "").split("#")[1] ?? "error";
    say(slug, response.status === 403 ? "danger" : "warning");
  } catch {
    say("error", "warning");
  } finally {
    $("submit").disabled = false;
  }
});

$("logout").addEventListener("click", async () => {
  await fetch("/api/v1/logout", { method: "POST" });
  location.reload();
});

(async () => {
  const response = await fetch("/api/v1/me");
  if (response.ok) {
    showCustomer(await response.json());
  }
})();

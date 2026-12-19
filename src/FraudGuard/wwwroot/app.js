"use strict";

const text = {
  en: {
    brand: "Demo Bank", title: "Sign in", phone: "Mobile number", password: "Password", submit: "Sign in",
    demoTitle: "Demo accounts", demo1: "no recent SIM change: signs in", demo2: "SIM swapped 2 hours ago: blocked",
    demo3: "SIM swapped 10 days ago: signs in", demoPassword: "Password for all: see the README.",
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
    brand: "البنك التجريبي", title: "تسجيل الدخول", phone: "رقم الجوال", password: "كلمة المرور", submit: "دخول",
    demoTitle: "حسابات تجريبية", demo1: "لا تغيير حديث للشريحة: يدخل", demo2: "بُدّلت الشريحة قبل ساعتين: محظور",
    demo3: "بُدّلت الشريحة قبل 10 أيام: يدخل", demoPassword: "كلمة المرور للجميع: انظر ملف README.",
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
    const slug = (problem.type ?? "").split("#")[1] ?? (response.status === 400 ? "invalid" : "error");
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

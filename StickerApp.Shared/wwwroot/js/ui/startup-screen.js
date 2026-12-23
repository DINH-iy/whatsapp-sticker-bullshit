// The static start screen in StickerApp/wwwroot/index.html shows before Blazor loads, so it cannot use the
// app's translations. This puts its few lines in the saved language and, after 8 seconds, shows the
// slow-start help. Loading keeps going underneath; Blazor replaces the whole screen when it is ready.
(() => {
    const screen = document.querySelector('[data-static-startup]');
    if (!screen) return;
    const words = {
        "nl": {
                "Loading": "Laden",
                "Getting your stickers…": "Je stickers ophalen…",
                "This is taking longer than normal. Your stickers are safe.": "Dit duurt langer dan normaal. Je stickers zijn veilig.",
                "Try again": "Opnieuw proberen",
                "Get help": "Hulp krijgen",
                "Loading keeps going while you wait.": "Het laden gaat door terwijl je wacht.",
                "Close Stik-er-in fully and open it again.": "Sluit Stik-er-in helemaal af en open het opnieuw.",
                "Still stuck? Restart your device. Your stickers stay saved on it.": "Nog steeds vast? Herstart je apparaat. Je stickers blijven erop bewaard."
        },
        "de": {
                "Loading": "Wird geladen",
                "Getting your stickers…": "Deine Sticker werden geladen…",
                "This is taking longer than normal. Your stickers are safe.": "Das dauert länger als sonst. Deine Sticker sind sicher.",
                "Try again": "Erneut versuchen",
                "Get help": "Hilfe bekommen",
                "Loading keeps going while you wait.": "Das Laden läuft weiter, während du wartest.",
                "Close Stik-er-in fully and open it again.": "Schließe Stik-er-in ganz und öffne es erneut.",
                "Still stuck? Restart your device. Your stickers stay saved on it.": "Hängt es immer noch? Starte dein Gerät neu. Deine Sticker bleiben darauf gespeichert."
        },
        "ro": {
                "Loading": "Se încarcă",
                "Getting your stickers…": "Îți pregătim autocolantele…",
                "This is taking longer than normal. Your stickers are safe.": "Durează mai mult decât de obicei. Autocolantele tale sunt în siguranță.",
                "Try again": "Încearcă din nou",
                "Get help": "Cere ajutor",
                "Loading keeps going while you wait.": "Încărcarea continuă cât aștepți.",
                "Close Stik-er-in fully and open it again.": "Închide complet Stik-er-in și deschide-l din nou.",
                "Still stuck? Restart your device. Your stickers stay saved on it.": "Tot blocat? Repornește dispozitivul. Autocolantele rămân salvate pe el."
        },
        "nb": {
                "Loading": "Laster inn",
                "Getting your stickers…": "Henter klistremerkene dine …",
                "This is taking longer than normal. Your stickers are safe.": "Dette tar lengre tid enn vanlig. Klistremerkene dine er trygge.",
                "Try again": "Prøv igjen",
                "Get help": "Få hjelp",
                "Loading keeps going while you wait.": "Innlastingen fortsetter mens du venter.",
                "Close Stik-er-in fully and open it again.": "Lukk Stik-er-in helt og åpne den igjen.",
                "Still stuck? Restart your device. Your stickers stay saved on it.": "Fortsatt fast? Start enheten på nytt. Klistremerkene blir liggende lagret på den."
        }
    };
    let language = 'en';
    try { language = localStorage.getItem('stickers.language') || 'en'; } catch { }
    const table = words[language];
    if (table) {
        document.documentElement.lang = language;
        for (const element of screen.querySelectorAll('[data-startup-text]')) {
            const text = table[element.dataset.startupText];
            if (!text) continue;
            if (element.hasAttribute('aria-label')) element.setAttribute('aria-label', text);
            else element.textContent = text;
        }
    }
    setTimeout(() => {
        if (!screen.isConnected) return;
        const status = screen.querySelector('.startup-status');
        const slow = 'This is taking longer than normal. Your stickers are safe.';
        status.textContent = table?.[slow] || slow;
        screen.querySelector('.startup-slow').hidden = false;
    }, 8000);
})();

// Bakasable Nav : anti-pubs pour YouTube.
//
// YouTube envoie ses pubs depuis ses propres serveurs, mêlées aux infos de la vidéo :
// les listes de serveurs de pubs ne suffisent pas. Ce script est ajouté par le navigateur
// au tout début de chaque page, avant les scripts de YouTube, et :
//   1. retire les pubs des infos envoyées au lecteur (adPlacements, adSlots, playerAds) ;
//   2. cache les encarts « Sponsorisé » de l'accueil, des recherches et de la colonne ;
//   3. passe tout seul une pub qui arriverait quand même (son coupé, avance rapide) ;
//   4. enlève la fenêtre « les bloqueurs de pubs ne sont pas autorisés ».
// Il ne fait rien en dehors de YouTube. Il prévient le navigateur du nombre de pubs retirées,
// pour le compteur du bouclier.
(() => {
  'use strict';

  if (!/(^|\.)(youtube\.com|youtube-nocookie\.com|youtubekids\.com)$/.test(location.hostname)) return;

  // ---------------------------------------------------------------- Compteur
  const webview = window.chrome && window.chrome.webview;
  let pending = 0;
  const counted = (n) => { pending += n; };
  setInterval(() => {
    if (pending <= 0) return;
    try { if (webview) webview.postMessage('bakasable:yt-ads:' + pending); } catch (e) { /* rien */ }
    pending = 0;
  }, 1000);

  // ---------------------------------------------------------------- 1. Infos du lecteur
  const AD_KEYS = ['adPlacements', 'adSlots', 'playerAds'];

  // Adresses dont la réponse peut contenir des pubs (lecteur, page de la vidéo, listes de lecture, Shorts).
  const AD_URL = /\/youtubei\/v1\/(player|get_watch|next|reel\/reel_watch_sequence)\b|\/playlist\?|\/watch\?|\/resolve_url/;

  // Dans un texte JSON : on renomme les clés de pubs, le lecteur ne les trouve plus.
  const neutralizeText = (text) => {
    if (typeof text !== 'string') return text;
    let found = false;
    for (const key of AD_KEYS) {
      const needle = '"' + key + '"';
      if (text.includes(needle)) {
        text = text.split(needle).join('"no_ads"');
        found = true;
      }
    }
    if (found) counted(1);
    return text;
  };

  // Dans un objet déjà lu : on enlève les clés de pubs, là où YouTube les range.
  const pruneObject = (o) => {
    if (!o || typeof o !== 'object') return;
    let found = false;
    const strip = (t) => {
      if (!t || typeof t !== 'object') return;
      for (const key of AD_KEYS) {
        if (Object.prototype.hasOwnProperty.call(t, key)) {
          delete t[key];
          found = true;
        }
      }
    };
    strip(o);
    strip(o.playerResponse);
    if (Array.isArray(o)) for (const item of o) if (item && typeof item === 'object') strip(item.playerResponse);
    const prefetch = o.endpoint && o.endpoint.watchEndpoint && o.endpoint.watchEndpoint.unserializedPrefetchData;
    if (prefetch) strip(prefetch.playerResponse);

    // Shorts : on retire les entrées marquées comme pub.
    for (const holder of [o, o.reelWatchSequenceResponse]) {
      if (!holder || !Array.isArray(holder.entries)) continue;
      const kept = holder.entries.filter((e) => !(e && e.command && e.command.reelWatchEndpoint &&
        e.command.reelWatchEndpoint.adClientParams && e.command.reelWatchEndpoint.adClientParams.isAd));
      if (kept.length !== holder.entries.length) {
        counted(holder.entries.length - kept.length);
        holder.entries = kept;
      }
    }
    if (found) counted(1);
  };

  const patched = new WeakSet();

  // Installe les crochets dans une fenêtre (la page, ou un cadre invisible créé par YouTube).
  const patchWindow = (w) => {
    if (!w || patched.has(w)) return;
    patched.add(w);

    // JSON.parse : chaque objet lu passe par pruneObject.
    const json = w.JSON;
    json.parse = new Proxy(json.parse, {
      apply(target, self, args) {
        const result = Reflect.apply(target, self, args);
        try { pruneObject(result); } catch (e) { /* rien */ }
        return result;
      },
    });

    // response.json() : même chose pour les réponses lues directement en objet.
    const responseProto = w.Response && w.Response.prototype;
    if (responseProto && responseProto.json) {
      responseProto.json = new Proxy(responseProto.json, {
        apply(target, self, args) {
          return Reflect.apply(target, self, args).then((result) => {
            try { pruneObject(result); } catch (e) { /* rien */ }
            return result;
          });
        },
      });
    }

    // fetch : pour les adresses du lecteur, on corrige le texte de la réponse avant que YouTube le lise.
    if (w.fetch) {
      w.fetch = new Proxy(w.fetch, {
        apply(target, self, args) {
          const promise = Reflect.apply(target, self, args);
          let url = '';
          try {
            const input = args[0];
            url = typeof input === 'string' ? input : (input && input.url) || String(input);
          } catch (e) { /* rien */ }
          if (!AD_URL.test(url)) return promise;
          return promise.then((response) => rewriteResponse(w, response));
        },
      });
    }

    // XMLHttpRequest : même correction pour les demandes faites à l'ancienne.
    const xhrProto = w.XMLHttpRequest && w.XMLHttpRequest.prototype;
    if (xhrProto) {
      const urls = new WeakMap();
      const fixedTexts = new WeakMap();
      xhrProto.open = new Proxy(xhrProto.open, {
        apply(target, self, args) {
          try { urls.set(self, String(args[1])); } catch (e) { /* rien */ }
          return Reflect.apply(target, self, args);
        },
      });
      for (const prop of ['responseText', 'response']) {
        const desc = Object.getOwnPropertyDescriptor(xhrProto, prop);
        if (!desc || !desc.get) continue;
        Object.defineProperty(xhrProto, prop, {
          configurable: desc.configurable,
          enumerable: desc.enumerable,
          get() {
            const value = desc.get.call(this);
            try {
              if (this.readyState !== 4 || !AD_URL.test(urls.get(this) || '')) return value;
              if (typeof value === 'string') {
                if (!fixedTexts.has(this)) fixedTexts.set(this, neutralizeText(value));
                return fixedTexts.get(this);
              }
              if (value && typeof value === 'object') pruneObject(value);
            } catch (e) { /* rien */ }
            return value;
          },
        });
      }
    }
  };

  const rewriteResponse = async (w, response) => {
    try {
      const text = await response.clone().text();
      const fixed = neutralizeText(text);
      if (fixed === text) return response;
      const copy = new w.Response(fixed, {
        status: response.status,
        statusText: response.statusText,
        headers: response.headers,
      });
      Object.defineProperties(copy, {
        url: { value: response.url },
        type: { value: response.type },
        redirected: { value: response.redirected },
      });
      return copy;
    } catch (e) {
      return response;
    }
  };

  patchWindow(window);

  // YouTube peut créer un cadre invisible pour récupérer un fetch « neuf » : on le corrige aussi.
  for (const prop of ['contentWindow', 'contentDocument']) {
    const desc = Object.getOwnPropertyDescriptor(HTMLIFrameElement.prototype, prop);
    if (!desc || !desc.get) continue;
    Object.defineProperty(HTMLIFrameElement.prototype, prop, {
      configurable: desc.configurable,
      enumerable: desc.enumerable,
      get() {
        const value = desc.get.call(this);
        try { patchWindow(prop === 'contentWindow' ? value : value && value.defaultView); } catch (e) { /* autre site */ }
        return value;
      },
    });
  }

  // Les infos de départ de la vidéo, écrites directement dans la page.
  for (const name of ['ytInitialPlayerResponse', 'playerResponse']) {
    let stored;
    try {
      Object.defineProperty(window, name, {
        configurable: true,
        enumerable: true,
        get() { return stored; },
        set(value) {
          try { pruneObject(value); } catch (e) { /* rien */ }
          stored = value;
        },
      });
    } catch (e) { /* déjà défini : on laisse */ }
  }

  // ---------------------------------------------------------------- 2. Encarts « Sponsorisé »
  const AD_BLOCKS = [
    '#masthead-ad',
    'ytd-ad-slot-renderer',
    'ytd-in-feed-ad-layout-renderer',
    'ytd-banner-promo-renderer',
    'ytd-statement-banner-renderer',
    'ytd-promoted-sparkles-web-renderer',
    'ytd-promoted-sparkles-text-search-renderer',
    'ytd-promoted-video-renderer',
    'ytd-compact-promoted-video-renderer',
    'ytd-display-ad-renderer',
    'ytd-video-masthead-ad-v3-renderer',
    'ytd-primetime-promo-renderer',
    'ytd-search-pyv-renderer',
    'ytd-companion-slot-renderer',
    'ytd-action-companion-ad-renderer',
    'ytd-player-legacy-desktop-watch-ads-renderer',
  ];
  const HIDE = AD_BLOCKS.concat([
    // La case entière de la grille d'accueil, pour ne pas laisser de trou.
    'ytd-rich-item-renderer:has(> #content > ytd-ad-slot-renderer)',
    'ytd-rich-section-renderer:has(ytd-statement-banner-renderer)',
    'ytd-engagement-panel-section-list-renderer[target-id="engagement-panel-ads"]',
    // Pubs posées sur la vidéo (bandeaux, produits).
    '.ytp-ad-overlay-container',
    '.ytp-featured-product',
    '.ytp-suggested-action',
  ]);

  let sheet = null;
  const ensureStyle = () => {
    try {
      if (!sheet) {
        sheet = new CSSStyleSheet();
        sheet.replaceSync(HIDE.join(',\n') + ' { display: none !important; }');
      }
      if (!document.adoptedStyleSheets.includes(sheet)) {
        document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
      }
    } catch (e) { /* navigateur trop ancien : les pubs restent visibles */ }
  };
  ensureStyle();

  // Pour le compteur : chaque encart caché compte une fois (pas ses morceaux rangés dedans).
  const seenBlocks = new WeakSet();
  const AD_BLOCKS_SELECTOR = AD_BLOCKS.join(',');
  const countBlocks = () => {
    for (const el of document.querySelectorAll(AD_BLOCKS_SELECTOR)) {
      if (seenBlocks.has(el)) continue;
      seenBlocks.add(el);
      if (!(el.parentElement && el.parentElement.closest(AD_BLOCKS_SELECTOR))) counted(1);
    }
  };

  // ---------------------------------------------------------------- 3. Pub qui passe quand même
  const SKIP_BUTTONS = '.ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-skip-ad-button, ' +
    '.ytp-ad-skip-button-slot button, .ytp-ad-overlay-close-button';
  let beforeAd = null; // son et vitesse d'avant la pub, pour les remettre après

  const skipAd = () => {
    const player = document.getElementById('movie_player') || document.querySelector('.html5-video-player');
    const video = player && player.querySelector('video');
    if (!video) return;

    if (player.classList.contains('ad-showing')) {
      if (!beforeAd) {
        beforeAd = { muted: video.muted, rate: video.playbackRate };
        counted(1);
      }
      video.muted = true;
      // Pub courte : on saute à la fin. Sinon (pub collée à la vidéo) : avance très rapide.
      if (isFinite(video.duration) && video.duration > 0 && video.duration < 180) {
        if (video.currentTime < video.duration - 0.1) video.currentTime = video.duration - 0.05;
      } else {
        video.playbackRate = 16;
      }
      for (const button of document.querySelectorAll(SKIP_BUTTONS)) button.click();
    } else if (beforeAd) {
      video.muted = beforeAd.muted;
      video.playbackRate = beforeAd.rate;
      beforeAd = null;
    }
  };

  // ---------------------------------------------------------------- 4. Fenêtre anti-bloqueur
  const removeWarning = () => {
    const message = document.querySelector('ytd-enforcement-message-view-model');
    if (!message) return;
    (message.closest('tp-yt-paper-dialog') || message).remove();
    for (const backdrop of document.querySelectorAll('tp-yt-iron-overlay-backdrop')) backdrop.remove();
    const video = document.querySelector('#movie_player video');
    if (video && video.paused) video.play().catch(() => { /* rien */ });
  };

  setInterval(() => {
    try {
      ensureStyle();
      skipAd();
      removeWarning();
      countBlocks();
    } catch (e) { /* page en train de changer : on réessaie au prochain tour */ }
  }, 400);
})();

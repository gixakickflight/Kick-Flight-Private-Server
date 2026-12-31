/**
 * Kick Flight Fenix Balance UI - Shared Internationalization (i18n) Module
 *
 * Vanilla JavaScript module supporting Spanish ('es', default) and English ('en').
 * - Serves correctly at /balance and root.
 * - Persists preference via localStorage with cookie fallback and in-memory fallback.
 * - Keyed dictionaries for exact, non-brittle translations.
 * - Zero external dependencies.
 */
(function (root, factory) {
  if (typeof define === "function" && define.amd) {
    define([], factory);
  } else if (typeof module === "object" && module.exports) {
    module.exports = factory();
  } else {
    root.BalanceI18n = factory();
  }
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  const STORAGE_KEY = "balance_lang";
  const COOKIE_NAME = "balance_lang";
  const SUPPORTED_LANGS = ["es", "en"];
  const DEFAULT_LANG = "es";

  const DICTIONARIES = {
    es: {
      common: {
        appName: "Kick Flight Fenix Balance",
        loading: "Cargando…",
        close: "Cerrar",
        cancel: "Cancelar",
        save: "Guardar",
        saving: "Guardando…",
        revert: "Revertir",
        reverting: "Revirtiendo…",
        apply: "Reiniciar API para aplicar",
        applying: "Reiniciando API…",
        export: "Exportar modificaciones",
        retry: "Reintentar",
        error: "Error",
        warning: "Advertencia",
        success: "Éxito",
        active: "Activo",
        inactive: "Inactivo",
        empty: "No hay elementos",
        noResults: "No se encontraron resultados",
        language: "Idioma",
        spanish: "Español",
        english: "English",
        secondsUnit: "s",
        metersUnit: "m",
        percentUnit: "%",
        yes: "Sí",
        no: "No",
        screensCount: "{shown} de {total} pantallas",
        itemsCount: "{shown} de {total} mostrados"
      },
      header: {
        title: "Kick Flight Fenix Balance",
        topHintMasters: "las modificaciones se guardan en <code>.local/masters-overrides</code> (nunca en <code>config/</code>) &mdash; reinicia la API para cargarlas",
        currentUser: "Usuario: {user}",
        logout: "Cerrar sesión",
        langLabel: "Idioma",
        langSelectAria: "Seleccionar idioma"
      },
      tabs: {
        kickers: "Kickers",
        discs: "Discos",
        text: "Texto",
        guardians: "Guardianes",
        carrySlowdown: "Ralentización",
        koth: "KotH",
        latestInformation: "Última información",
        health: "Salud",
        maintenance: "Mantenimiento",
        clientUpdate: "Actualización de cliente",
        news: "Anuncios de balance"
      },
      filters: {
        searchPlaceholder: "Filtrar por nombre o id",
        searchAria: "Filtrar lista por nombre o identificador",
        allRarities: "Todas las rarezas",
        allTypes: "Todos los tipos",
        rarityNormal: "Normal",
        rarityRare: "Rara",
        raritySuperRare: "Súper Rara",
        rarityUltraRare: "Ultra Rara"
      },
      footer: {
        unsavedChanges: "Cambios sin guardar: {count}",
        save: "Guardar",
        revert: "Revertir",
        apply: "Reiniciar API para aplicar",
        export: "Exportar modificaciones",
        note: "los cambios se escriben en el directorio de modificaciones; reinicia la API para cargarlos",
        savedSuccess: "Guardado correctamente.",
        saveFailed: "Error al guardar: {err}",
        revertedSuccess: "Modificaciones revertidas.",
        revertFailed: "Error al revertir: {err}",
        appliedSuccess: "API reiniciada correctamente.",
        applyFailed: "No se pudo reiniciar la API. Tus cambios siguen guardados; inténtalo de nuevo y, si vuelve a fallar, avisa a quien administra el servidor.",
        applyFailedDetail: "Detalle técnico: {err}",
        applyPending: "Hay modificaciones pendientes de aplicar.",
        applyUpToDate: "Todo aplicado y sincronizado.",
        noTablesToSave: "Nada que guardar",
        savingTable: "Guardando masters_{table}.json ...",
        savedTableSuccess: "ok se guardó la modificación masters_{table}.json ({rows} filas)",
        savedTableError: "falló masters_{table}.json: {err}",
        savedToOverrideDir: "Guardado en el directorio de modificaciones - haz clic en \"Reiniciar API para aplicar\" para cargarlas",
        revertingMasters: "Recargando los maestros ...",
        revertedMastersSuccess: "Maestros recargados",
        revertedMastersError: "Error al recargar: {err}",
        confirmRestart: "¿Reiniciar la API para cargar las modificaciones guardadas?\n\nSe interrumpen las partidas en curso: los jugadores en partida se desconectan o pierden el estado del combate.\n\n{pending}",
        pendingOverrides: "Modificación(es) pendiente(s): {list}\n\n",
        restartingApi: "Reiniciando la API…",
        restartedApiSuccess: "API reiniciada y saludable tras {seconds}s ({probes} sondeo(s))",
        stillPendingOverrides: "Aún pendientes: {list}",
        noPendingOverrides: "Sin modificaciones pendientes: la API ha cargado todas las modificaciones"
      },
      login: {
        title: "Iniciar sesión · Kick Flight Fenix Balance",
        heading: "Kick Flight Fenix Balance",
        langLabel: "Idioma",
        usernameLabel: "Usuario",
        usernamePlaceholder: "Nombre de usuario",
        passwordLabel: "Contraseña",
        passwordPlaceholder: "Contraseña",
        submit: "Iniciar sesión",
        submitting: "Iniciando sesión…",
        failed: "Credenciales incorrectas o inicio de sesión fallido",
        locked: "Credenciales incorrectas o cuenta bloqueada"
      },
      kickerPanel: {
        stats: "Estadísticas",
        statsEmpty: "no hay fila en kicker_parameter para este kicker",
        passive: "Habilidad pasiva",
        passiveEmpty: "sin fila de habilidad pasiva",
        skill: "Habilidad Kicker (KS)",
        skillEmpty: "sin fila de habilidad kicker",
        special: "Habilidad especial (SP)",
        specialEmpty: "sin fila de habilidad especial",
        attacks: "Ataques básicos",
        attacksSub: "Impactos, colisiones y proyectiles",
        attacksEmpty: "sin ataques configurados",
        addRow: "+ Añadir fila",
        addRowTitle: "Añadir fila a masters_{table}.json para {link} {val}",
        deleteRow: "Eliminar fila",
        deleteRowTitle: "Eliminar esta fila",
        revertTable: "Revertir tabla",
        overridden: "modificado"
      },
      discPanel: {
        guide: "Los nombres aparecen en inglés y español; las claves originales se conservan. Abre ? con clic, toque o teclado para ver qué cambia el valor. Los multiplicadores de daño son por impacto; la animación determina el número de golpes.",
        parameters: "Parámetros del disco",
        skill: "Habilidad del disco",
        effects: "Efectos y condiciones",
        effectsEmpty: "sin efectos adicionales",
        condition: "Condición",
        trap: "Trampa",
        heal: "Curación",
        blowOff: "Empuje / Salto",
        pullIn: "Atracción",
        collision: "Colisión",
        hit: "Impacto"
      },
      textPanel: {
        title: "Textos de la interfaz (masters_translation.json)",
        screenLabel: "Pantalla:",
        otherScreen: "(claves usadas desde código / enums)",
        searchPlaceholder: "Filtrar por clave o texto…",
        keyCol: "Clave",
        valCol: "Texto en pantalla",
        wireframeToggle: "Mostrar wireframe",
        otherScreenDesc: "filas de traducción que ningún prefab de UI referencia directamente: nombres de enums y textos buscados por clave",
        screenMeta: "{count} textos localizados · masters_translation.json",
        boxesLegend: "cajas: elemento de texto",
        noTranslation: "sin traducción (en blanco en el juego)",
        outsideCanvas: "fuera del canvas (contenido con desplazamiento / layout group)",
        noRowInMasters: "sin fila en masters_translation.json (en blanco en juego) - ejecuta scripts/generate_translations.py"
      },
      latestInformation: {
        title: "Última información",
        meta: "Edita la página de avisos que se abre en Fenix desde Avisos → Última información.",
        announcementSection: "Página de anuncio",
        savedAt: "Guardado {time}",
        modeSection: "Modo de anuncio",
        modeText: "Texto sin formato",
        modeHtml: "HTML enriquecido",
        modeUrl: "URL externa",
        pageTitleLabel: "Título del anuncio (opcional)",
        pageTitlePlaceholder: "ej. ¡Evento de fin de semana!",
        bodyLabel: "Contenido del aviso",
        bodyPlaceholder: "Escribe aquí el texto que verán los jugadores al entrar a Noticias...",
        urlLabel: "URL externa (HTTP o HTTPS)",
        urlPlaceholder: "https://ejemplo.com/noticias",
        counterText: "{chars} caracteres (máx. {max})",
        counterHtml: "{bytes} bytes (máx. {max})",
        previewTitle: "Vista previa en vivo",
        saveBtn: "Guardar anuncio",
        savingBtn: "Guardando anuncio...",
        saveSuccess: "Anuncio guardado correctamente.",
        saveFailed: "Error al guardar anuncio: {err}",
        loadFailed: "No se pudo cargar la página actual: {err}",
        sidebarDesc: "Avisos que se muestran en Última información dentro del juego",
        savingPage: "guardando página ...",
        pageSaved: "página guardada; aparecerá la próxima vez que se abra Última información",
        failedStatus: "error: {err}"
      },
      health: {
        title: "Salud",
        meta: "Telemetría en bucle local del servidor de juego (/admin/ops/*): resultados de partidas, excepciones de clientes y desglose de combates",
        windowDeploy: "Esta versión",
        window24h: "Últimas 24 h",
        window7d: "Últimos 7 días",
        summarySection: "Resumen operativo",
        battles: "Partidas",
        exceptions: "Excepciones",
        rate: "Tasa de error",
        drilldownSection: "Detalle de combate",
        sidebarCount: "Resultados, excepciones de clientes y desglose",
        sidebarProblems: "{count} problema(s) en la ventana seleccionada",
        errorPrefix: "no se pudo leer la telemetría: ",
        loadingText: "cargando telemetría...",
        battleIdPlaceholder: "ID de combate (ej. 20261020-123456-abc)",
        inspectBtn: "Inspeccionar combate",
        thFingerprint: "Huella (Fingerprint)",
        thCount: "Ocurrencias",
        thFirstSeen: "Primera vez",
        thLastSeen: "Última vez",
        statusServer: "Servidor API",
        statusPhoton: "Servidor Photon",
        statusFixtures: "Datos cargados",
        statusUptime: "Tiempo activo",
        noExceptions: "Sin excepciones registradas en este período.",
        inspectLoading: "Cargando información del combate...",
        sidebarDesc: "Resultados, excepciones de clientes y desglose de combates",
        matchOutcomes: "Resultados de partidas",
        playerStatuses: "Estados de jugadores",
        clientExceptions: "Excepciones de clientes por huella",
        problemMatches: "Partidas con problemas",
        telemetryWriter: "Escritor de telemetría",
        howItReaches: "Cómo llega a la API",
        drillDownBtn: "inspeccionar",
        openById: "O abrir una partida por ID",
        openBtn: "Abrir",
        loadingTelemetry: "cargando telemetría...",
        couldNotReadTelemetry: "no se pudo leer la telemetría: {err}",
        noExceptionsInWindow: "sin reportes de error en esta ventana",
        noProblemMatchesInWindow: "sin partidas con problemas en esta ventana",
        thKind: "Tipo",
        thCount: "Total",
        thFingerprintSignature: "Huella / firma",
        thUsers: "Usuarios",
        thAppVersions: "Versiones",
        thLast: "Última",
        thBattle: "Partida",
        thOutcome: "Resultado",
        thRoster: "Plantilla",
        thType: "Tipo",
        thParticipants: "Participantes",
        outcomes: {
          clean: "limpia",
          partial: "parcial",
          abandoned: "abandonada",
          neverStarted: "nunca iniciada (legado)",
          startFailed: "fallo al iniciar",
          queueCancelled: "cancelada en cola",
          running: "en curso",
          matching: "emparejando"
        },
        statuses: {
          completed: "completado",
          reconnected: "reconectado",
          reconnectFailed: "reconexión fallida",
          droppedSilent: "desconexión silenciosa",
          relaunched: "reiniciado",
          matchingFailures: "fallos de emparejamiento",
          matchingTimeouts: "tiempos agotados",
          cancelled: "cancelado",
          exceptions: "excepciones"
        },
        metaWindow: "ventana", metaSince: "desde", metaRelease: "versión", metaRun: "ejecución", metaStore: "almacén",
        metaQueue: "cola", metaWritten: "escritos", metaDropped: "descartados", metaErrors: "errores", metaTrackedBattles: "combates seguidos",
        lastError: "último error", outcomeOpen: "abierta", rule: "regla", field: "escenario", humans: "humanos", bots: "bots", created: "creada",
        statusOpen: "abierta", statusDroppedSilent: "desconexión silenciosa", outcomeClean: "limpia", outcomePartial: "parcial", outcomeAbandoned: "abandonada", outcomeNeverStarted: "nunca iniciada (legado)", outcomeStartFailed: "fallo al iniciar", outcomeQueueCancelled: "cancelada en cola", outcomeRunning: "en curso", outcomeMatching: "emparejando",
        exceptionsError: "no se pudieron leer las excepciones: {err}", custom: "personalizada"
      },
      maintenance: {
        title: "Mantenimiento",
        meta: "Control de mantenimiento en bucle local del servidor (/admin/maintenance): inactivo / advertencia / 503 total",
        currentState: "Estado actual",
        sidebarCount: "Modo de mantenimiento del servidor y aviso",
        errorPrefix: "no se pudo leer el estado: ",
        savingPrefix: "estableciendo mantenimiento a {mode} ...",
        savedPrefix: "el mantenimiento ahora está en {mode}",
        failedPrefix: "falló: {err}",
        modeOff: "Inactivo (Servidor abierto a todos)",
        modeWarning: "Aviso previo (Acceso permitido con advertencia)",
        modeHard: "Mantenimiento total (Acceso bloqueado con 503)",
        startsAtLabel: "Inicio programado (ISO 8601 UTC)",
        endsAtLabel: "Fin programado (ISO 8601 UTC)",
        noticeLabel: "Mensaje de aviso / mantenimiento",
        applyBtn: "Actualizar mantenimiento",
        applyingBtn: "Actualizando...",
        statusSuccess: "Mantenimiento actualizado.",
        statusFailed: "Error al actualizar mantenimiento: {err}",
        readFailed: "No se pudo leer el estado: {err}",
        sidebarDesc: "Modo de mantenimiento del servidor y texto de aviso",
        settingMaintenance: "estableciendo mantenimiento a {mode} ...",
        maintenanceIsNow: "el mantenimiento ahora es {mode}",
        failedStatus: "error: {err}"
      },
      clientUpdate: {
        title: "Actualización de cliente",
        meta: "Control del popup de actualización forzosa independientemente para Android e iOS.",
        currentState: "Estado actual en el servidor",
        readFailed: "No se pudo leer el estado: {err}",
        effectiveState: "Estado efectivo: {state}",
        androidGate: "Android",
        iosGate: "iOS",
        minVersionLabel: "Versión mínima requerida",
        currentVersionLabel: "Versión actual de despliegue",
        forceUpdateLabel: "Exigir actualización forzosa",
        storeUrlLabel: "URL de descarga / tienda",
        restoreDefaults: "Restablecer valores de despliegue",
        saveBtn: "Guardar configuración de actualización",
        savingBtn: "Guardando...",
        saveSuccess: "Configuración de actualización guardada.",
        saveFailed: "Error al guardar configuración: {err}",
        sidebarDesc: "Control de versión mínima de cliente por plataforma",
        settingsSaved: "configuración de actualización guardada y persistida",
        failedStatus: "error: {err}"
      },
      news: {
        title: "Anuncios de balance",
        intro: "Escribe y publica las noticias sobre cambios de discos y kickers. Los jugadores solo ven lo publicado.",
        openSection: "Ver los anuncios",
        writeAnnouncement: "Escribir un anuncio",
        close: "Cerrar",
        loading: "Cargando…",
        someone: "otra persona",
        drafts: "Borradores (los jugadores no los ven)",
        publishedList: "Publicados",
        unpublishedList: "Retirados (ya no los ven los jugadores)",
        noDrafts: "No hay borradores esperando.",
        noPublished: "Todavía no se ha publicado nada.",
        noTitle: "(sin título)",
        tagDraft: "Borrador",
        tagAutoDraft: "Borrador automático",
        tagPublished: "Publicado",
        tagUnpublished: "Retirado",
        tagUnpublishedEdits: "Tiene cambios sin publicar",
        tagMoreChanges: "Hay cambios nuevos",
        updatedBy: "Última edición: {who}, {when}",
        badgeTitle: "Borradores esperando: {count}",
        preview: "Ver como jugador",
        edit: "Editar",
        translations: "Traducciones",
        publish: "Publicar",
        publishChanges: "Publicar cambios",
        publishEllipsis: "Publicar…",
        unpublish: "Retirar",
        dismiss: "Descartar",
        delete: "Borrar",
        confirm: "Confirmar",
        confirmUnpublish: "¿Retirar «{title}»? Los jugadores dejarán de verlo.",
        confirmDismiss: "¿Descartar «{title}»? Esos cambios no se anunciarán.",
        confirmDelete: "¿Borrar «{title}»? No se puede deshacer.",
        confirmPublish: "¿Publicar «{title}»? Todos los jugadores podrán verlo.",
        popupTitle: "Anuncio listo para revisar",
        previewTitle: "Así lo verán los jugadores",
        popupText: "Elige un idioma para ver la página. Nada se publica hasta que pulses Confirmar.",
        popupMoreChanges: "Hubo más cambios desde que alguien editó este texto. Pulsa Editar para añadirlos.",
        languages: "Idiomas",
        langOriginal: "original",
        langReady: "lista",
        langPending: "traduciendo…",
        langFallback: "se verá el original",
        publishing: "Publicando…",
        publishedTitle: "¡Publicado!",
        publishedText: "Los jugadores ya pueden verlo en la pestaña «Cambios de equilibrio».",
        publicLink: "Ver «Cambios de equilibrio»",
        changedBeforePublish: "{who} guardó cambios mientras mirabas. Revisa la página otra vez antes de confirmar.",
        keptAsDraft: "El borrador se ha guardado. Lo encontrarás en «Anuncios de balance», dentro de Borradores.",
        unavailable: "El reinicio funcionó, pero no pudimos preparar el anuncio ahora mismo. Míralo más tarde en «Anuncios de balance».",
        draftUnchanged: "No hay nada nuevo desde el último borrador, que sigue esperando.",
        seeDraft: "Ver el borrador",
        noChanges: "No hay cambios que anunciar",
        applyBusy: "{who} ya está reiniciando. Espera a que termine y vuelve a intentarlo.",
        serverNoAnswer: "el servidor no respondió como se esperaba",
        back: "← Todos los anuncios",
        backToEditor: "← Volver al texto",
        fieldTitle: "Título",
        fieldBody: "Texto",
        writingLanguage: "Idioma en el que escribes",
        template: "Plantilla",
        templateChoose: "Empezar con una plantilla…",
        templateChanges: "Lista de cambios",
        templateOne: "Un solo ajuste",
        templateFix: "Corrección de un problema",
        templateReplace: "La plantilla sustituirá el título y el texto. ¿Continuar?",
        toolbar: "Formato del texto",
        toolHeading: "Título de sección",
        toolBold: "Negrita",
        toolItalic: "Cursiva",
        toolList: "Lista",
        toolQuote: "Cita",
        toolLink: "Enlace",
        toolInsert: "Insertar disco o kicker",
        sampleText: "texto",
        sampleLink: "texto del enlace",
        helpTitle: "Cómo escribir",
        helpHeading: "título de sección",
        helpHeadingExample: "## Discos",
        helpBold: "negrita (Ctrl+B)",
        helpBoldExample: "**importante**",
        helpItalic: "cursiva (Ctrl+I)",
        helpItalicExample: "*un detalle*",
        helpList: "punto de una lista",
        helpListExample: "- Más daño",
        helpQuote: "cita",
        helpQuoteExample: "> Gracias por jugar",
        helpLink: "enlace",
        helpLinkExample: "[nuestra web](https://…)",
        helpName: "disco o kicker con su imagen: escribe {{ y elige",
        helpNameExample: "{{ Nombre }}",
        previewLive: "Vista previa",
        previewFailed: "No se pudo actualizar la vista previa.",
        saved: "Guardado",
        saving: "Guardando…",
        unsaved: "Sin guardar",
        notSaved: "No se pudo guardar",
        notSavedConflict: "Sin guardar: hay cambios de otra persona",
        notStarted: "Escribe para empezar",
        needTitleAndText: "Para guardar, añade un título y un texto",
        saveFirst: "Primero hace falta guardar: añade un título y un texto.",
        saveFailed: "No se pudo guardar. Tu texto sigue aquí.",
        unsavedNew: "Tienes un anuncio a medio escribir sin guardar.",
        continueWriting: "Seguir escribiendo",
        leaveUnsaved: "Hay texto sin guardar que se perderá. ¿Continuar?",
        editingPublished: "Este anuncio está publicado. Los jugadores no verán tus cambios hasta que pulses Publicar.",
        publishedDone: "¡Publicado! Los jugadores ya pueden verlo.",
        conflict: "{who} guardó cambios mientras escribías. Tu texto sigue en pantalla: cópialo o elige qué versión conservar.",
        copyMine: "Copiar mi texto",
        takeTheirs: "Ver la versión de {who}",
        keepMine: "Guardar la mía (reemplaza la de {who})",
        loadTheirs: "Ver la otra versión",
        confirmTakeTheirs: "Se cargará la otra versión. Copia antes tu texto si lo quieres conservar. ¿Continuar?",
        yourPrevious: "Tu texto anterior (cópialo si lo necesitas)",
        copied: "Texto copiado.",
        copyByHand: "No se pudo copiar solo. El texto está seleccionado: pulsa Ctrl+C.",
        moreChanges: "Hubo más cambios desde que editaste",
        addNew: "Agregar los nuevos",
        keepText: "Dejar mi texto",
        blockedNames: "No se puede publicar: no reconocemos estos nombres: {names}. Corrígelos en el texto.",
        unknownIntro: "Nombres que no reconocemos (marcados en rojo). Hay que corregirlos antes de publicar:",
        didYouMean: "¿Querías decir…?",
        noSuggestion: "No encontramos uno parecido.",
        asDisc: "«{name}»: ¿Convertir en disco?",
        asKicker: "«{name}»: ¿Convertir en kicker?",
        convert: "Convertir",
        pickerLabel: "Discos y kickers",
        pickerEmpty: "Sin resultados",
        groupDiscs: "Discos",
        groupKickers: "Kickers",
        discNumber: "Disco {id}",
        kickerNumber: "Kicker {id}",
        changesTitle: "Cambios detectados",
        noDetected: "No hay cambios detectados para este anuncio.",
        insert: "Insertar",
        teamOnly: "Solo visible para el equipo",
        buff: "Mejora",
        nerf: "Empeora",
        adjust: "Ajuste",
        noteAdded: "Nuevo en el juego",
        noteRemoved: "Ya no está en el juego",
        noteNoEffect: "Puede que no se note en el juego",
        noteOther: "Nota para el equipo",
        noteCheckValue: "Revisa este valor",
        fTargetArea: "Forma de la zona de objetivo",
        fAttribute: "Atributo de la habilidad",
        fDamageMin: "Daño (nivel 1)",
        fDamageMax: "Daño (nivel 10)",
        fHpMin: "PV (nivel 1)",
        fHpMax: "PV (nivel 10)",
        fAttackMin: "Ataque (nivel 1)",
        fAttackMax: "Ataque (nivel 10)",
        fCooldownMin: "Recarga (nivel 1)",
        fCooldownMax: "Recarga",
        fSkillCooldown: "Recarga interna de la habilidad",
        fRange: "Alcance",
        fSpeed: "Velocidad",
        fHp: "PV",
        fAttack: "Ataque",
        fDefense: "Defensa",
        fHpScaling: "Escalado de PV",
        fAttackScaling: "Escalado de ataque",
        fSize: "Tamaño del cuerpo",
        fBoost: "Recuperación de impulso",
        fChargeMove: "Carga especial al moverse",
        fChargeHit: "Carga especial por golpe básico",
        fKickerCooldown: "Recarga de la habilidad de kicker",
        fKickerPower: "Potencia de la habilidad de kicker",
        fKickerRange: "Alcance de la habilidad de kicker",
        fKickerSpeed: "Velocidad de la habilidad de kicker",
        fKickerSkill: "Habilidad de kicker",
        fSpecialDuration: "Duración de la habilidad especial",
        fSpecialDamage: "Daño de la habilidad especial",
        fSpecialRange: "Alcance de la habilidad especial",
        fSpecial: "Habilidad especial",
        fHealing: "Curación",
        fKnockback: "Empuje",
        fPull: "Atracción",
        fTrap: "Trampa",
        fStatus: "Efecto de estado",
        fEffectDuration: "Duración del efecto",
        fBasicAttack: "Ataque básico, golpe {n}",
        fPassive: "Habilidad pasiva",
        fMovement: "Movimiento",
        fTargeting: "Apuntado automático",
        fOther: "Otro valor",
        translationsTitle: "Traducciones",
        translationsIntro: "El texto original está en {lang}. Puedes leer y corregir cada traducción.",
        trReady: "lista",
        trPending: "traduciendo…",
        trOutdated: "el original cambió",
        trFailed: "no se pudo traducir",
        trNone: "sin traducción",
        saveCorrection: "Guardar corrección",
        stillCorrect: "Sigue siendo correcta",
        translateAgain: "Traducir de nuevo",
        confirmRetranslate: "La nueva traducción automática sustituirá este texto escrito a mano, y los jugadores no lo verán hasta que esté lista (mientras tanto ven el original). ¿Continuar?",
        trSaved: "Guardado.",
        trRequested: "Pedimos una nueva traducción.",
        trErrUnavailable: "La traducción automática no está disponible ahora mismo.",
        trErrBadResult: "La traducción automática no salió bien. Vuelve a intentarlo o escríbela a mano.",
        trErrTooLong: "El texto es demasiado largo para traducirlo automáticamente.",
        trErrLimit: "Se alcanzó el límite de traducciones de hoy o de este anuncio.",
        trOriginalMeanwhile: "Mientras tanto, los jugadores verán el idioma original.",
        errOffline: "No pudimos hablar con el servidor. Inténtalo de nuevo en un momento.",
        errSlow: "El servidor tarda demasiado en responder. Inténtalo de nuevo.",
        errGeneric: "Algo no salió bien. Inténtalo de nuevo; si sigue igual, avisa al equipo técnico.",
        errChanged: "Alguien cambió este anuncio mientras tanto.",
        changedByTryAgain: "{who} cambió este anuncio. La lista ya está al día: revísalo y vuelve a intentarlo.",
        errNotFound: "Ese anuncio ya no existe.",
        errTooLong: "El texto es demasiado largo.",
        errTitleLong: "El título es demasiado largo (máximo 120 letras).",
        errTitleRequired: "Falta el título.",
        errBodyRequired: "Falta el texto.",
        errUnknownName: "Hay nombres de discos o kickers que no reconocemos.",
        errLanguage: "Ese idioma no está disponible.",
        errTranslationEmpty: "La traducción necesita título y texto.",
        errTranslationMissing: "Todavía no hay traducción en ese idioma.",
        errStatus: "Eso no se puede hacer con este anuncio en su estado actual.",
        errNothingToMerge: "No hay cambios nuevos que añadir.",
        errBusy: "Ya hay un reinicio en marcha.",
        errStore: "No se pueden leer o guardar los anuncios en este momento. Avisa al equipo técnico.",
        compareFailed: "No pudimos detectar los cambios del último reinicio. Puedes escribir el anuncio a mano.",
        tryAgain: "Reintentar"
      },
      apiErrors: {
        unauthorized: "Sesión expirada o no autorizada. Por favor inicia sesión de nuevo.",
        forbidden: "Acceso denegado (origen o credenciales no válidas).",
        notFound: "Recurso no encontrado.",
        methodNotAllowed: "Método no permitido.",
        conflict: "Conflicto de concurrencia: el archivo fue modificado por otro proceso o usuario.",
        internalError: "Error interno del servidor.",
        networkError: "Error de conexión con el servidor.",
        invalidCredentials: "Usuario o contraseña incorrectos.",
        badRequest: "Solicitud no válida o datos mal formateados.",
        tooManyRequests: "Inicio de sesión temporalmente no disponible por exceso de intentos. Intenta más tarde.",
        serviceUnavailable: "Servicio no disponible temporalmente.",
        unsupportedMediaType: "Tipo de medio no compatible."
      }
    },
    en: {
      common: {
        appName: "Kick Flight Fenix Balance",
        loading: "Loading…",
        close: "Close",
        cancel: "Cancel",
        save: "Save",
        saving: "Saving…",
        revert: "Revert",
        reverting: "Reverting…",
        apply: "Restart API to apply",
        applying: "Restarting API…",
        export: "Export overrides",
        retry: "Retry",
        error: "Error",
        warning: "Warning",
        success: "Success",
        active: "Active",
        inactive: "Inactive",
        empty: "No items",
        noResults: "No matching items found",
        language: "Language",
        spanish: "Español",
        english: "English",
        secondsUnit: "s",
        metersUnit: "m",
        percentUnit: "%",
        yes: "Yes",
        no: "No",
        screensCount: "{shown} of {total} screens",
        itemsCount: "{shown} of {total} shown"
      },
      header: {
        title: "Kick Flight Fenix Balance",
        topHintMasters: "saves write <code>.local/masters-overrides</code> (never <code>config/</code>) &mdash; restart the API to load them",
        currentUser: "User: {user}",
        logout: "Log out",
        langLabel: "Language",
        langSelectAria: "Select language"
      },
      tabs: {
        kickers: "Kickers",
        discs: "Discs",
        text: "Text",
        guardians: "Guardians",
        carrySlowdown: "Carry slowdown",
        koth: "KotH",
        latestInformation: "Latest information",
        health: "Health",
        maintenance: "Maintenance",
        clientUpdate: "Client update",
        news: "Balance announcements"
      },
      filters: {
        searchPlaceholder: "Filter by name or id",
        searchAria: "Filter list by name or id",
        allRarities: "All rarities",
        allTypes: "All types",
        rarityNormal: "Normal",
        rarityRare: "Rare",
        raritySuperRare: "Super Rare",
        rarityUltraRare: "Ultra Rare"
      },
      footer: {
        unsavedChanges: "Unsaved changes: {count}",
        save: "Save",
        revert: "Revert",
        apply: "Restart API to apply",
        export: "Export overrides",
        note: "saves write the override dir; restart the API to load them",
        savedSuccess: "Saved successfully.",
        saveFailed: "Save failed: {err}",
        revertedSuccess: "Overrides reverted.",
        revertFailed: "Revert failed: {err}",
        appliedSuccess: "API restarted successfully.",
        applyFailed: "The API could not be restarted. Your changes are still saved; try again and, if it keeps failing, tell the server administrator.",
        applyFailedDetail: "Technical detail: {err}",
        applyPending: "There are pending overrides to apply.",
        applyUpToDate: "All overrides are applied and active.",
        noTablesToSave: "Nothing to save",
        savingTable: "Saving masters_{table}.json ...",
        savedTableSuccess: "ok wrote override masters_{table}.json ({rows} rows)",
        savedTableError: "fail masters_{table}.json: {err}",
        savedToOverrideDir: "Saved to the override dir - click \"Restart API to apply\" to load them",
        revertingMasters: "Reloading the masters ...",
        revertedMastersSuccess: "Masters reloaded",
        revertedMastersError: "Reload failed: {err}",
        confirmRestart: "Restart the API to load the saved overrides?\n\nLive matches are dropped: players in a match disconnect or lose the battle state.\n\n{pending}",
        pendingOverrides: "Pending override(s): {list}\n\n",
        restartingApi: "Restarting the API…",
        restartedApiSuccess: "API restarted and healthy after {seconds}s ({probes} probe(s))",
        stillPendingOverrides: "Still pending: {list}",
        noPendingOverrides: "No pending overrides: the API has loaded every override"
      },
      login: {
        title: "Sign in · Kick Flight Fenix Balance",
        heading: "Kick Flight Fenix Balance",
        langLabel: "Language",
        usernameLabel: "Username",
        usernamePlaceholder: "Username",
        passwordLabel: "Password",
        passwordPlaceholder: "Password",
        submit: "Sign in",
        submitting: "Signing in…",
        failed: "Sign in failed",
        locked: "Account locked or invalid credentials"
      },
      kickerPanel: {
        stats: "Stats",
        statsEmpty: "no kicker_parameter row for this kicker",
        passive: "Passive ability",
        passiveEmpty: "no kicker_ability row for this kicker",
        skill: "Kicker Skill (KS)",
        skillEmpty: "no skill row for this kicker",
        special: "Special Skill (SP)",
        specialEmpty: "no special_skill row for this kicker",
        attacks: "Basic attacks",
        attacksSub: "Hits, collisions and bullets",
        attacksEmpty: "no weapon attacks configured",
        addRow: "+ Add row",
        addRowTitle: "Add a row to masters_{table}.json for {link} {val}",
        deleteRow: "Delete row",
        deleteRowTitle: "Delete this row",
        revertTable: "Revert table",
        overridden: "overridden"
      },
      discPanel: {
        guide: "Field names are shown in English and Spanish; raw master keys remain unchanged. Open ? with a click, tap, or keyboard to read what the value affects. Damage multipliers are per hit; the animation sets the hit count.",
        parameters: "Disc parameters",
        skill: "Disc skill",
        effects: "Effects and conditions",
        effectsEmpty: "no extra effect rows",
        condition: "Condition",
        trap: "Trap",
        heal: "Heal",
        blowOff: "Blow off",
        pullIn: "Pull in",
        collision: "Collision",
        hit: "Hit"
      },
      textPanel: {
        title: "Client UI Text (masters_translation.json)",
        screenLabel: "Screen:",
        otherScreen: "(keys used from code / enums)",
        searchPlaceholder: "Filter by key or text…",
        keyCol: "Key",
        valCol: "Screen text",
        wireframeToggle: "Show wireframe",
        otherScreenDesc: "translation rows that no UI prefab references directly: enum names and texts looked up by key",
        screenMeta: "{count} localized texts · masters_translation.json",
        boxesLegend: "boxes: text element",
        noTranslation: "no translation (blank in game)",
        outsideCanvas: "outside the canvas (scroll content / layout group)",
        noRowInMasters: "no row in masters_translation.json (blank in game) - run scripts/generate_translations.py"
      },
      latestInformation: {
        title: "Latest information",
        meta: "Edit the announcement page opened in Fenix from Notices → Latest information.",
        announcementSection: "Announcement page",
        savedAt: "Saved {time}",
        modeSection: "Announcement mode",
        modeText: "Plain text",
        modeHtml: "Rich HTML",
        modeUrl: "External URL",
        pageTitleLabel: "Announcement title (optional)",
        pageTitlePlaceholder: "e.g. Weekend Special Event!",
        bodyLabel: "Notice content",
        bodyPlaceholder: "Enter notice text displayed to players in the news screen...",
        urlLabel: "External URL (HTTP or HTTPS)",
        urlPlaceholder: "https://example.com/news",
        counterText: "{chars} characters (max {max})",
        counterHtml: "{bytes} bytes (max {max})",
        previewTitle: "Live preview",
        saveBtn: "Save announcement",
        savingBtn: "Saving announcement...",
        saveSuccess: "Announcement saved successfully.",
        saveFailed: "Failed to save announcement: {err}",
        loadFailed: "Could not load current announcement: {err}",
        sidebarDesc: "Announcements shown in the in-game Latest Information screen",
        savingPage: "saving page ...",
        pageSaved: "page saved; it appears the next time Latest information is opened",
        failedStatus: "failed: {err}"
      },
      health: {
        title: "Health",
        meta: "the game server's loopback-only /admin/ops/* telemetry: match outcomes, client exceptions and a battle drill-down",
        windowDeploy: "This release",
        window24h: "Last 24 h",
        window7d: "Last 7 days",
        summarySection: "Operational summary",
        battles: "Battles",
        exceptions: "Exceptions",
        rate: "Error rate",
        drilldownSection: "Battle drill-down",
        sidebarCount: "Outcomes, client exceptions and a battle drill-down",
        sidebarProblems: "{count} problem match(es) in the selected window",
        errorPrefix: "could not read telemetry: ",
        loadingText: "loading telemetry...",
        battleIdPlaceholder: "Battle ID (e.g. 20261020-123456-abc)",
        inspectBtn: "Inspect battle",
        thFingerprint: "Fingerprint",
        thCount: "Occurrences",
        thFirstSeen: "First seen",
        thLastSeen: "Last seen",
        statusServer: "API Server",
        statusPhoton: "Photon Server",
        statusFixtures: "Fixtures loaded",
        statusUptime: "Uptime",
        noExceptions: "No exceptions recorded in this window.",
        inspectLoading: "Loading battle details...",
        sidebarDesc: "Outcomes, client exceptions and a battle drill-down",
        matchOutcomes: "Match outcomes",
        playerStatuses: "Player statuses",
        clientExceptions: "Client exceptions by fingerprint",
        problemMatches: "Problem matches",
        telemetryWriter: "Telemetry writer",
        howItReaches: "How it reaches the API",
        drillDownBtn: "drill down",
        openById: "Or open a battle by id",
        openBtn: "Open",
        loadingTelemetry: "loading telemetry...",
        couldNotReadTelemetry: "could not read telemetry: {err}",
        noExceptionsInWindow: "no client error reports in this window",
        noProblemMatchesInWindow: "no problem matches in this window",
        thKind: "Kind",
        thCount: "Count",
        thFingerprintSignature: "Fingerprint / signature",
        thUsers: "Users",
        thAppVersions: "App versions",
        thLast: "Last",
        thBattle: "Battle",
        thOutcome: "Outcome",
        thRoster: "Roster",
        thType: "Type",
        thParticipants: "Participants",
        outcomes: {
          clean: "clean",
          partial: "partial",
          abandoned: "abandoned",
          neverStarted: "never started (legacy)",
          startFailed: "start failed",
          queueCancelled: "queue cancelled",
          running: "running",
          matching: "matching"
        },
        statuses: {
          completed: "completed",
          reconnected: "reconnected",
          reconnectFailed: "reconnect failed",
          droppedSilent: "dropped silent",
          relaunched: "relaunched",
          matchingFailures: "matching failures",
          matchingTimeouts: "matching timeouts",
          cancelled: "cancelled",
          exceptions: "exceptions"
        },
        metaWindow: "window", metaSince: "since", metaRelease: "release", metaRun: "run", metaStore: "store",
        metaQueue: "queue", metaWritten: "written", metaDropped: "dropped", metaErrors: "errors", metaTrackedBattles: "tracked battles",
        lastError: "last error", outcomeOpen: "open", rule: "rule", field: "field", humans: "humans", bots: "bots", created: "created",
        statusOpen: "open", statusDroppedSilent: "dropped silent", outcomeClean: "clean", outcomePartial: "partial", outcomeAbandoned: "abandoned", outcomeNeverStarted: "never started (legacy)", outcomeStartFailed: "start failed", outcomeQueueCancelled: "queue cancelled", outcomeRunning: "running", outcomeMatching: "matching",
        exceptionsError: "could not read exceptions: {err}", custom: "custom"
      },
      maintenance: {
        title: "Maintenance",
        meta: "the game server's loopback-only /admin/maintenance toggle: off / soft notice / hard 503",
        currentState: "Current state",
        sidebarCount: "Server maintenance mode and notice text",
        errorPrefix: "could not read the state: ",
        savingPrefix: "setting maintenance to {mode} ...",
        savedPrefix: "maintenance is now {mode}",
        failedPrefix: "failed: {err}",
        modeOff: "Off (Server open to everyone)",
        modeWarning: "Soft notice (Access allowed with notice)",
        modeHard: "Hard 503 (Access blocked)",
        startsAtLabel: "Scheduled start (ISO 8601 UTC)",
        endsAtLabel: "Scheduled end (ISO 8601 UTC)",
        noticeLabel: "Notice / maintenance message",
        applyBtn: "Update maintenance",
        applyingBtn: "Updating...",
        statusSuccess: "Maintenance updated.",
        statusFailed: "Failed to update maintenance: {err}",
        readFailed: "Could not read state: {err}",
        sidebarDesc: "Server maintenance mode and notice text",
        settingMaintenance: "setting maintenance to {mode} ...",
        maintenanceIsNow: "maintenance is now {mode}",
        failedStatus: "failed: {err}"
      },
      clientUpdate: {
        title: "Client update",
        meta: "Control the existing forced-update popup independently for Android and iOS.",
        currentState: "Current server state",
        readFailed: "Could not read state: {err}",
        effectiveState: "Effective state: {state}",
        androidGate: "Android",
        iosGate: "iOS",
        minVersionLabel: "Minimum required version",
        currentVersionLabel: "Current deployed version",
        forceUpdateLabel: "Force client update",
        storeUrlLabel: "Store / download URL",
        restoreDefaults: "Restore deployment defaults",
        saveBtn: "Save update settings",
        savingBtn: "Saving...",
        saveSuccess: "Update settings saved.",
        saveFailed: "Failed to save update settings: {err}",
        sidebarDesc: "Forced client update gate by platform",
        settingsSaved: "client update settings saved and persisted",
        failedStatus: "failed: {err}"
      },
      news: {
        title: "Balance announcements",
        intro: "Write and publish news about disc and kicker changes. Players only see what is published.",
        openSection: "See announcements",
        writeAnnouncement: "Write an announcement",
        close: "Close",
        loading: "Loading…",
        someone: "someone else",
        drafts: "Drafts (players cannot see these)",
        publishedList: "Published",
        unpublishedList: "Taken down (players no longer see these)",
        noDrafts: "No drafts are waiting.",
        noPublished: "Nothing has been published yet.",
        noTitle: "(no title)",
        tagDraft: "Draft",
        tagAutoDraft: "Automatic draft",
        tagPublished: "Published",
        tagUnpublished: "Taken down",
        tagUnpublishedEdits: "Has unpublished changes",
        tagMoreChanges: "New changes available",
        updatedBy: "Last edited by {who}, {when}",
        badgeTitle: "Drafts waiting: {count}",
        preview: "Preview",
        edit: "Edit",
        translations: "Translations",
        publish: "Publish",
        publishChanges: "Publish changes",
        publishEllipsis: "Publish…",
        unpublish: "Unpublish",
        dismiss: "Discard",
        delete: "Delete",
        confirm: "Confirm",
        confirmUnpublish: "Take down “{title}”? Players will no longer see it.",
        confirmDismiss: "Discard “{title}”? Those changes will not be announced.",
        confirmDelete: "Delete “{title}”? This cannot be undone.",
        confirmPublish: "Publish “{title}”? Every player will be able to see it.",
        popupTitle: "Announcement ready to review",
        previewTitle: "This is what players will see",
        popupText: "Pick a language to see the page. Nothing is published until you press Confirm.",
        popupMoreChanges: "There were more changes after someone edited this text. Press Edit to add them.",
        languages: "Languages",
        langOriginal: "original",
        langReady: "ready",
        langPending: "translating…",
        langFallback: "shows the original",
        publishing: "Publishing…",
        publishedTitle: "Published!",
        publishedText: "Players can now see it in the “Balance changes” tab.",
        publicLink: "Open “Balance changes”",
        changedBeforePublish: "{who} saved changes while you were looking. Check the page again before confirming.",
        keptAsDraft: "The draft is saved. You will find it in “Balance announcements”, under Drafts.",
        unavailable: "The restart worked, but we could not prepare the announcement right now. Check “Balance announcements” later.",
        draftUnchanged: "Nothing new since the last draft, which is still waiting.",
        seeDraft: "See the draft",
        noChanges: "There are no changes to announce",
        applyBusy: "{who} is already restarting. Wait for it to finish, then try again.",
        serverNoAnswer: "the server did not answer as expected",
        back: "← All announcements",
        backToEditor: "← Back to the text",
        fieldTitle: "Title",
        fieldBody: "Text",
        writingLanguage: "Language you are writing in",
        template: "Template",
        templateChoose: "Start from a template…",
        templateChanges: "List of changes",
        templateOne: "A single adjustment",
        templateFix: "A problem that was fixed",
        templateReplace: "The template will replace the title and text. Continue?",
        toolbar: "Text formatting",
        toolHeading: "Heading",
        toolBold: "Bold",
        toolItalic: "Italic",
        toolList: "List",
        toolQuote: "Quote",
        toolLink: "Link",
        toolInsert: "Insert disc or kicker",
        sampleText: "text",
        sampleLink: "link text",
        helpTitle: "How to write",
        helpHeading: "section heading",
        helpHeadingExample: "## Discs",
        helpBold: "bold (Ctrl+B)",
        helpBoldExample: "**important**",
        helpItalic: "italic (Ctrl+I)",
        helpItalicExample: "*a detail*",
        helpList: "item in a list",
        helpListExample: "- More damage",
        helpQuote: "quote",
        helpQuoteExample: "> Thanks for playing",
        helpLink: "link",
        helpLinkExample: "[our website](https://…)",
        helpName: "disc or kicker with its picture: type {{ and choose",
        helpNameExample: "{{ Name }}",
        previewLive: "Preview",
        previewFailed: "The preview could not be updated.",
        saved: "Saved",
        saving: "Saving…",
        unsaved: "Not saved yet",
        notSaved: "Could not save",
        notSavedConflict: "Not saved: someone else made changes",
        notStarted: "Start writing",
        needTitleAndText: "Add a title and some text to save",
        saveFirst: "It needs to be saved first: add a title and some text.",
        saveFailed: "Could not save. Your text is still here.",
        unsavedNew: "You have an unfinished announcement that is not saved.",
        continueWriting: "Keep writing",
        leaveUnsaved: "There is unsaved text that will be lost. Continue?",
        editingPublished: "This announcement is published. Players will not see your changes until you press Publish.",
        publishedDone: "Published! Players can see it now.",
        conflict: "{who} saved changes while you were writing. Your text is still on screen: copy it or choose which version to keep.",
        copyMine: "Copy my text",
        takeTheirs: "See the version from {who}",
        keepMine: "Save mine (replaces the one from {who})",
        loadTheirs: "See the other version",
        confirmTakeTheirs: "The other version will be loaded. Copy your text first if you want to keep it. Continue?",
        yourPrevious: "Your previous text (copy it if you need it)",
        copied: "Text copied.",
        copyByHand: "Could not copy automatically. The text is selected: press Ctrl+C.",
        moreChanges: "There were more changes since you edited",
        addNew: "Add the new ones",
        keepText: "Keep my text",
        blockedNames: "Cannot publish: we do not recognise these names: {names}. Fix them in the text.",
        unknownIntro: "Names we do not recognise (marked in red). Fix them before publishing:",
        didYouMean: "Did you mean…?",
        noSuggestion: "We found nothing similar.",
        asDisc: "“{name}”: turn into a disc?",
        asKicker: "“{name}”: turn into a kicker?",
        convert: "Convert",
        pickerLabel: "Discs and kickers",
        pickerEmpty: "No results",
        groupDiscs: "Discs",
        groupKickers: "Kickers",
        discNumber: "Disc {id}",
        kickerNumber: "Kicker {id}",
        changesTitle: "Detected changes",
        noDetected: "No detected changes for this announcement.",
        insert: "Insert",
        teamOnly: "Only visible to the team",
        buff: "Buff",
        nerf: "Nerf",
        adjust: "Adjustment",
        noteAdded: "New in the game",
        noteRemoved: "No longer in the game",
        noteNoEffect: "May not make a difference in the game",
        noteOther: "Note for the team",
        noteCheckValue: "Please check this value",
        fTargetArea: "Target area shape",
        fAttribute: "Skill attribute",
        fDamageMin: "Damage (level 1)",
        fDamageMax: "Damage (level 10)",
        fHpMin: "HP (level 1)",
        fHpMax: "HP (level 10)",
        fAttackMin: "Attack (level 1)",
        fAttackMax: "Attack (level 10)",
        fCooldownMin: "Cooldown (level 1)",
        fCooldownMax: "Cooldown",
        fSkillCooldown: "Internal skill cooldown",
        fRange: "Range",
        fSpeed: "Speed",
        fHp: "HP",
        fAttack: "Attack",
        fDefense: "Defense",
        fHpScaling: "HP scaling",
        fAttackScaling: "Attack scaling",
        fSize: "Body size",
        fBoost: "Boost recovery",
        fChargeMove: "Special charge while moving",
        fChargeHit: "Special charge per basic hit",
        fKickerCooldown: "Kicker skill cooldown",
        fKickerPower: "Kicker skill power",
        fKickerRange: "Kicker skill range",
        fKickerSpeed: "Kicker skill speed",
        fKickerSkill: "Kicker skill",
        fSpecialDuration: "Special skill duration",
        fSpecialDamage: "Special skill damage",
        fSpecialRange: "Special skill range",
        fSpecial: "Special skill",
        fHealing: "Healing",
        fKnockback: "Knockback",
        fPull: "Pull",
        fTrap: "Trap",
        fStatus: "Status effect",
        fEffectDuration: "Effect duration",
        fBasicAttack: "Basic attack, hit {n}",
        fPassive: "Passive ability",
        fMovement: "Movement",
        fTargeting: "Auto-targeting",
        fOther: "Another value",
        translationsTitle: "Translations",
        translationsIntro: "The original text is in {lang}. You can read and correct each translation.",
        trReady: "ready",
        trPending: "translating…",
        trOutdated: "original changed",
        trFailed: "translation failed",
        trNone: "no translation",
        saveCorrection: "Save correction",
        stillCorrect: "It is still correct",
        translateAgain: "Translate again",
        confirmRetranslate: "The new automatic translation will replace this hand-written text, and players will not see it until the new one is ready (meanwhile they see the original). Continue?",
        trSaved: "Saved.",
        trRequested: "A new translation has been requested.",
        trErrUnavailable: "Automatic translation is not available right now.",
        trErrBadResult: "The automatic translation did not come out right. Try again or write it by hand.",
        trErrTooLong: "The text is too long to translate automatically.",
        trErrLimit: "The translation limit for today or for this announcement has been reached.",
        trOriginalMeanwhile: "Meanwhile, players will see the original language.",
        errOffline: "We could not reach the server. Try again in a moment.",
        errSlow: "The server is taking too long to answer. Try again.",
        errGeneric: "Something went wrong. Try again; if it keeps happening, tell the technical team.",
        errChanged: "Someone changed this announcement in the meantime.",
        changedByTryAgain: "{who} changed this announcement. The list is now up to date: check it and try again.",
        errNotFound: "That announcement no longer exists.",
        errTooLong: "The text is too long.",
        errTitleLong: "The title is too long (120 characters at most).",
        errTitleRequired: "The title is missing.",
        errBodyRequired: "The text is missing.",
        errUnknownName: "Some disc or kicker names are not recognised.",
        errLanguage: "That language is not available.",
        errTranslationEmpty: "The translation needs a title and some text.",
        errTranslationMissing: "There is no translation in that language yet.",
        errStatus: "That cannot be done with this announcement as it is now.",
        errNothingToMerge: "There are no new changes to add.",
        errBusy: "A restart is already running.",
        errStore: "Announcements cannot be read or saved right now. Tell the technical team.",
        compareFailed: "We could not detect the changes from the last restart. You can write the announcement by hand.",
        tryAgain: "Try again"
      },
      apiErrors: {
        unauthorized: "Session expired or unauthorized. Please sign in again.",
        forbidden: "Access denied (invalid origin or credentials).",
        notFound: "Resource not found.",
        methodNotAllowed: "Method not allowed.",
        conflict: "Concurrency conflict: configuration modified by another process or user.",
        internalError: "Internal server error.",
        networkError: "Network connection error.",
        invalidCredentials: "Sign in failed",
        badRequest: "Bad request or invalid parameters.",
        tooManyRequests: "Sign in temporarily unavailable due to too many attempts. Please try again later.",
        serviceUnavailable: "Service temporarily unavailable.",
        unsupportedMediaType: "Unsupported media type."
      }
    }
  };

  // Bot AI data localization structures

  function parseCookieLang() {
    try {
      if (typeof document === "undefined" || !document.cookie) return null;
      const match = document.cookie.match(new RegExp("(?:^|;\\s*)" + COOKIE_NAME + "=([^;]+)"));
      if (match && match[1]) {
        const val = decodeURIComponent(match[1]).trim().toLowerCase();
        if (SUPPORTED_LANGS.indexOf(val) !== -1) return val;
      }
    } catch (_) {}
    return null;
  }

  function parseStorageLang() {
    try {
      if (typeof window !== "undefined" && window.localStorage) {
        const val = (window.localStorage.getItem(STORAGE_KEY) || "").trim().toLowerCase();
        if (SUPPORTED_LANGS.indexOf(val) !== -1) return val;
      }
    } catch (_) {}
    return null;
  }

  function getStoredLang() {
    const fromCookie = parseCookieLang();
    if (fromCookie) return fromCookie;
    const fromStorage = parseStorageLang();
    if (fromStorage) return fromStorage;
    return DEFAULT_LANG;
  }

  let currentLang = getStoredLang();
  const listeners = [];

  function saveStoredLang(lang) {
    try {
      if (typeof window !== "undefined" && window.localStorage) {
        window.localStorage.setItem(STORAGE_KEY, lang);
      }
    } catch (_) {}

    try {
      if (typeof document !== "undefined") {
        document.cookie = COOKIE_NAME + "=" + encodeURIComponent(lang) + "; path=/; max-age=31536000; SameSite=Lax";
      }
    } catch (_) {}
  }

  function resolvePath(obj, path) {
    if (!obj || !path) return undefined;
    const parts = path.split(".");
    let curr = obj;
    for (let i = 0; i < parts.length; i++) {
      if (curr === null || curr === undefined || typeof curr !== "object") return undefined;
      curr = curr[parts[i]];
    }
    return curr;
  }

  const BalanceI18n = {
    DEFAULT_LANG: DEFAULT_LANG,
    SUPPORTED_LANGS: SUPPORTED_LANGS,
    dictionaries: DICTIONARIES,

    getLang: function () {
      return currentLang;
    },

    setLang: function (lang) {
      const normalized = (lang || "").trim().toLowerCase();
      const validLang = SUPPORTED_LANGS.indexOf(normalized) !== -1 ? normalized : DEFAULT_LANG;
      if (validLang === currentLang) {
        saveStoredLang(validLang);
        if (typeof document !== "undefined" && document.documentElement) {
          document.documentElement.lang = validLang;
        }
        return validLang;
      }
      currentLang = validLang;
      saveStoredLang(validLang);
      if (typeof document !== "undefined" && document.documentElement) {
        document.documentElement.lang = validLang;
      }
      for (let i = 0; i < listeners.length; i++) {
        try {
          listeners[i](validLang);
        } catch (e) {
          if (typeof console !== "undefined") console.error("i18n listener error:", e);
        }
      }
      return validLang;
    },

    onLangChange: function (callback) {
      if (typeof callback === "function" && listeners.indexOf(callback) === -1) {
        listeners.push(callback);
      }
    },

    offLangChange: function (callback) {
      const idx = listeners.indexOf(callback);
      if (idx !== -1) listeners.splice(idx, 1);
    },

    t: function (key, params) {
      const dict = DICTIONARIES[currentLang] || DICTIONARIES[DEFAULT_LANG];
      let val = resolvePath(dict, key);
      if (val === undefined || val === null) {
        const fallbackDict = DICTIONARIES[DEFAULT_LANG];
        val = resolvePath(fallbackDict, key);
      }
      if (val === undefined || val === null) {
        const enDict = DICTIONARIES.en;
        val = resolvePath(enDict, key);
      }
      if (val === undefined || val === null) {
        return key;
      }
      if (typeof val !== "string") return val;
      if (params && typeof params === "object") {
        return val.replace(/\{([a-zA-Z0-9_-]+)\}/g, function (match, pKey) {
          return Object.prototype.hasOwnProperty.call(params, pKey) ? String(params[pKey]) : match;
        });
      }
      return val;
    },

    applyTranslations: function (root) {
      const container = root || (typeof document !== "undefined" ? document : null);
      if (!container || typeof container.querySelectorAll !== "function") return;

      const i18nElements = container.querySelectorAll("[data-i18n]");
      for (let i = 0; i < i18nElements.length; i++) {
        const el = i18nElements[i];
        const key = el.getAttribute("data-i18n");
        if (key) el.textContent = BalanceI18n.t(key);
      }

      const htmlElements = container.querySelectorAll("[data-i18n-html]");
      for (let i = 0; i < htmlElements.length; i++) {
        const el = htmlElements[i];
        const key = el.getAttribute("data-i18n-html");
        if (key) el.innerHTML = BalanceI18n.t(key);
      }

      const placeholderElements = container.querySelectorAll("[data-i18n-placeholder]");
      for (let i = 0; i < placeholderElements.length; i++) {
        const el = placeholderElements[i];
        const key = el.getAttribute("data-i18n-placeholder");
        if (key) el.setAttribute("placeholder", BalanceI18n.t(key));
      }

      const titleElements = container.querySelectorAll("[data-i18n-title]");
      for (let i = 0; i < titleElements.length; i++) {
        const el = titleElements[i];
        const key = el.getAttribute("data-i18n-title");
        if (key) el.setAttribute("title", BalanceI18n.t(key));
      }

      const ariaElements = container.querySelectorAll("[data-i18n-aria-label]");
      for (let i = 0; i < ariaElements.length; i++) {
        const el = ariaElements[i];
        const key = el.getAttribute("data-i18n-aria-label");
        if (key) el.setAttribute("aria-label", BalanceI18n.t(key));
      }

      if (typeof document !== "undefined" && document.documentElement) {
        document.documentElement.lang = currentLang;
      }
    },

    translateApiError: function (rawError) {
      if (!rawError) return BalanceI18n.t("apiErrors.internalError");
      const err = String(rawError).trim();
      const lower = err.toLowerCase();
      if (lower.indexOf("too many requests") !== -1 || lower.indexOf("429") !== -1 || lower.indexOf("temporarily unavailable") !== -1) {
        return BalanceI18n.t("apiErrors.tooManyRequests");
      }
      if (lower.indexOf("unauthorized") !== -1 || lower.indexOf("session") !== -1 || lower.indexOf("401") !== -1 || lower.indexOf("authentication required") !== -1) {
        return BalanceI18n.t("apiErrors.unauthorized");
      }
      if (lower.indexOf("forbidden") !== -1 || lower.indexOf("host") !== -1 || lower.indexOf("origin") !== -1 || lower.indexOf("403") !== -1) {
        return BalanceI18n.t("apiErrors.forbidden");
      }
      if (lower.indexOf("404") !== -1 || lower.indexOf("not found") !== -1 || lower.indexOf("no route") !== -1) {
        return BalanceI18n.t("apiErrors.notFound");
      }
      if (lower.indexOf("405") !== -1 || lower.indexOf("method not allowed") !== -1) {
        return BalanceI18n.t("apiErrors.methodNotAllowed");
      }
      if (lower.indexOf("415") !== -1 || lower.indexOf("unsupported media") !== -1) {
        return BalanceI18n.t("apiErrors.unsupportedMediaType");
      }
      if (lower.indexOf("409") !== -1 || lower.indexOf("conflict") !== -1 || lower.indexOf("modified externally") !== -1 || lower.indexOf("concurrencia") !== -1) {
        return BalanceI18n.t("apiErrors.conflict");
      }
      if (lower.indexOf("400") !== -1 || lower.indexOf("bad request") !== -1) {
        return BalanceI18n.t("apiErrors.badRequest");
      }
      if (lower.indexOf("500") !== -1 || lower.indexOf("internal server error") !== -1) {
        return BalanceI18n.t("apiErrors.internalError");
      }
      if (lower.indexOf("503") !== -1 || lower.indexOf("database unavailable") !== -1) {
        return BalanceI18n.t("apiErrors.serviceUnavailable");
      }
      if (lower.indexOf("sign in failed") !== -1 || lower.indexOf("credential") !== -1 || lower.indexOf("locked") !== -1 || lower.indexOf("username or password") !== -1 || lower.indexOf("login") !== -1) {
        return BalanceI18n.t("login.failed");
      }
      if (lower.indexOf("network") !== -1 || lower.indexOf("fetch") !== -1) {
        return BalanceI18n.t("apiErrors.networkError");
      }
      return err;
    },




  };

  // Sync html lang immediately on evaluation if possible
  if (typeof document !== "undefined" && document.documentElement) {
    document.documentElement.lang = currentLang;
  }

  return BalanceI18n;
});

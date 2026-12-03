import i18n from "i18next";
import { initReactI18next } from "react-i18next";
import es from "./locales/es.json";

// Único idioma soportado (español de México), sin selector ni detección de
// idioma del navegador -- a pedido, se sacó la opción de cambiar a inglés.
i18n.use(initReactI18next).init({
  resources: {
    es: { translation: es },
  },
  lng: "es",
  fallbackLng: "es",
  interpolation: { escapeValue: false },
});

export default i18n;

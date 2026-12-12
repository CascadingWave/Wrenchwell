// Run 8 W6-F M10 (K8-109, ruling K8-110): the app id comes from the BUILD PROFILE. eas.json sets APP_VARIANT per profile;
// the production profile ships under the production id (com.wrenchwell.technician - awaiting the Orchestrator's
// confirmation, K8-110), every other profile (development, preview, a local run) keeps app.json's ".dev" id so a dev build
// never replaces the store app. Android backup stays off (app.json allowBackup false) on every profile.
type ExpoConfig = {
  android?: { package?: string; allowBackup?: boolean; [k: string]: unknown };
  ios?: { bundleIdentifier?: string; [k: string]: unknown };
  [k: string]: unknown;
};

const ProductionId = 'com.wrenchwell.technician';

export default function appConfig({ config }: { config: ExpoConfig }): ExpoConfig {
  if (process.env.APP_VARIANT !== 'production') {
    return { ...config, android: { ...config.android, allowBackup: false } };
  }

  return {
    ...config,
    android: { ...config.android, package: ProductionId, allowBackup: false },
    ios: { ...config.ios, bundleIdentifier: ProductionId },
  };
}

namespace Chitrio.Login.Services;

/// <summary>The few customer-facing lines, English and Hindi (no em-dashes, no vendor names beyond the sign-in brands).</summary>
public static class LoginText
{
    public static string L(bool hi, string en, string h) => hi ? h : en;

    public static string Error(bool hi, string code) => code switch
    {
        "cancelled" => L(hi, "Login was cancelled.", "लॉगिन रद्द हुआ।"),
        "email" => L(hi, "Your Google email is not verified, so we could not log you in.", "आपका Google ईमेल सत्यापित नहीं है, इसलिए लॉगिन नहीं हो सका।"),
        "expired" => L(hi, "The login took too long. Please try again.", "लॉगिन में बहुत समय लगा। फिर से कोशिश करें।"),
        "exists" => L(hi, "This email already has an account in this shop. Please log in with your password once (use Forgot password if needed).",
                         "इस ईमेल से इस दुकान में पहले से खाता है। एक बार पासवर्ड से लॉगिन करें (ज़रूरत हो तो पासवर्ड भूल गए का उपयोग करें)।"),
        "staff" => L(hi, "This account belongs to the shop team. Please use the owner login.", "यह खाता दुकान की टीम का है। मालिक वाला लॉगिन उपयोग करें।"),
        "disabled" => L(hi, "This account is not active. Please contact the shop.", "यह खाता सक्रिय नहीं है। दुकान से संपर्क करें।"),
        "closed" => L(hi, "This shop is not taking new accounts right now.", "यह दुकान अभी नए खाते नहीं बना रही है।"),
        "approval" => L(hi, "Your account is made and waits for the shop's approval.", "आपका खाता बन गया है और दुकान की मंज़ूरी का इंतज़ार है।"),
        _ => L(hi, "We could not log you in. Please try again.", "लॉगिन नहीं हो सका। फिर से कोशिश करें।"),
    };
}

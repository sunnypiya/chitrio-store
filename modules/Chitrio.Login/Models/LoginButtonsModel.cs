namespace Chitrio.Login.Models;

public class LoginButtonsModel
{
    public bool Hi { get; set; }
    public bool Google { get; set; }
    public bool Otp { get; set; }
    /// <summary>login | register | checkout</summary>
    public string Place { get; set; }
    public string ReturnUrl { get; set; }
    public string StartUrl { get; set; }
}

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace VanyaTools.Native
{
    internal static class OpenAiImageSettings
    {
        private static string PathFor()=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VanyaTools","openai-token.bin");
        internal static string Token()
        {
            try{if(File.Exists(PathFor()))return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(PathFor()),null,DataProtectionScope.CurrentUser));}catch{}
            return (Environment.GetEnvironmentVariable("OPENAI_API_KEY")??Environment.GetEnvironmentVariable("OPENAI_API_KEY",EnvironmentVariableTarget.User)??"").Trim();
        }
        internal static FrameworkElement View(Action<string,bool> status)
        {
            var panel=new StackPanel{Margin=new Thickness(6)};panel.Children.Add(new TextBlock{Text="Прямой OpenAI API · генерация формы и развёрток. Ключ хранится зашифрованным для текущего пользователя Windows.",TextWrapping=TextWrapping.Wrap});
            var key=new PasswordBox{Margin=new Thickness(0,5,0,5),Password=Token()};panel.Children.Add(key);
            var save=new Button{Content="Сохранить ключ OpenAI"};panel.Children.Add(save);save.Click+=(_,__)=>{try{if(key.Password.Trim().Length<8)throw new InvalidOperationException("Введите API-ключ OpenAI.");Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathFor()));File.WriteAllBytes(PathFor(),ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Password.Trim()),null,DataProtectionScope.CurrentUser));status("Ключ OpenAI сохранён.",false);}catch(Exception error){status(error.Message,true);}};
            return DockerSettings.Section("ИИ · OpenAI API",panel);
        }
    }
}

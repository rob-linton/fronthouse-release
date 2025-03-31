using System.Windows.Forms;

namespace RedisGraphViewer
{
    public static class Prompt
    {
        public static string Show(string text, string defaultValue = "")
        {
            var prompt = new Form() { Width = 500, Height = 150, Text = text };
            var input = new TextBox() { Left = 50, Top = 20, Width = 400, Text = defaultValue };
            var confirmation = new Button() { Text = "Ok", Left = 350, Width = 100, Top = 50, DialogResult = DialogResult.OK };
            prompt.Controls.Add(input);
            prompt.Controls.Add(confirmation);
            prompt.AcceptButton = confirmation;

            return prompt.ShowDialog() == DialogResult.OK ? input.Text : defaultValue;
        }
    }
}
' A control of the project, written in Visual Basic: the designer loads it from the project's build output.
Public Class StatusBadge
    Inherits Border

    Private ReadOnly _label As New TextBlock With {.Foreground = Brushes.White, .Margin = New Thickness(6, 2, 6, 2)}

    Public Sub New()
        Background = Brushes.SeaGreen
        CornerRadius = New CornerRadius(8)
        Child = _label
        Text = "Ready"
    End Sub

    Public Property Text As String
        Get
            Return _label.Text
        End Get
        Set(value As String)
            _label.Text = value
        End Set
    End Property
End Class

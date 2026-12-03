Class MainWindow

    Private Sub okButton_Click(sender As Object, e As RoutedEventArgs)
        status.Text = "Signed in as " & userBox.Text
    End Sub

    Private Sub CancelButton_Click(sender As Object, e As RoutedEventArgs) Handles cancelButton.Click
        Close()
    End Sub

    Private Sub MainWindow_Loaded(sender As Object, e As RoutedEventArgs) Handles Me.Loaded
        userBox.Focus()
    End Sub
End Class

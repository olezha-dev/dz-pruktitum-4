using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using dz_pruktikum4;

namespace dz_pruktikum4
{
    [Serializable]
    internal class GameSaveData
    {
        public int PlayerHP { get; set; }
        public int EnemyHP { get; set; }
        public int Tick { get; set; }
        public DateTime StartTime { get; set; }
        public int CastAttempts { get; set; }
    }
}
